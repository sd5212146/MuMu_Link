using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Media;

/// <summary>
/// 用 ffmpeg 子进程做解码：把 H.265/H.264 裸流从 stdin 灌进去，stdout 出 NV12 原始帧。
/// 优点是不依赖额外 DLL、实现稳定；缺点是有一次进程间管道拷贝。
/// 硬件解码后端见 MediaFoundationDecoder（默认优先用它）。
/// </summary>
public sealed class FfmpegPipeDecoder : IVideoDecoder
{
    private readonly Process _proc;
    private readonly BlockingCollection<PendingPacket> _queue = new(24);
    private readonly ConcurrentQueue<FrameMeta> _meta = new();
    private readonly Thread _stdinThread;
    private readonly Thread _stdoutThread;
    private volatile bool _stopping;
    private int _width;
    private int _height;
    private int _frameBytes;
    private byte[] _frame = Array.Empty<byte>();

    public string BackendName => "ffmpeg-pipe";
    public event Action<RawFrame>? FrameReady;
    public event Action? PacketDropped;

    private readonly record struct PendingPacket(byte[] Data, int Length, long PtsUs, bool IsConfig, long RecvTs);
    private readonly record struct FrameMeta(long PtsUs, long RecvTs, long WriteTs);

    // 分段计时：拆出“我们自己排队”与“ffmpeg 攒帧”各占多少（定位延迟用的）
    private double _qEwma, _fEwma;
    private long _emitCount;

    public FfmpegPipeDecoder(string ffmpegPath, string codecName, int width, int height, int outputThreads = 0, string? probeArgs = null, string? extraInputArgs = null)
    {
        _width = width;
        _height = height;
        _frameBytes = width * height * 3 / 2;
        _frame = new byte[_frameBytes];

        string inFmt = codecName switch
        {
            "h264" => "h264",
            "av1" => "av1",
            _ => "hevc",
        };

        // 注意：不要加 `-fflags nobuffer`！实测它会让 ffmpeg 从管道输入只解出 1 帧就停止输出
        // （DEV/tools/DecoderTest 可复现：p32+nobuffer=1 帧，p32-only=235 帧）
        string probe = probeArgs ?? "-probesize 32 -analyzeduration 0 -flags low_delay";
        // extraInputArgs：显卡解码时在这里加 `-hwaccel d3d11va -hwaccel_output_format d3d11 -vf hwdownload,format=nv12`
        string extra = string.IsNullOrWhiteSpace(extraInputArgs) ? "" : extraInputArgs.Trim() + " ";
        var args = $"-hide_banner -loglevel error {probe} " +
                   $"{extra}-f {inFmt} -i pipe:0 -pix_fmt nv12 -f rawvideo -an -sn pipe:1";
        if (outputThreads > 0) args = $"-threads {outputThreads.ToString(CultureInfo.InvariantCulture)} " + args;
        Logger.D("ffmpeg args: " + args);

        var psi = new ProcessStartInfo
        {
            FileName = ffmpegPath,
            Arguments = args,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        _proc = new Process { StartInfo = psi, EnableRaisingEvents = true };
        _proc.ErrorDataReceived += (_, e) => { if (e.Data != null) Logger.D("[ffmpeg] " + e.Data); };
        _proc.Start();
        _proc.BeginErrorReadLine();

        _stdinThread = new Thread(StdinLoop) { IsBackground = true, Name = "ffmpeg-stdin", Priority = ThreadPriority.AboveNormal };
        _stdoutThread = new Thread(StdoutLoop) { IsBackground = true, Name = "ffmpeg-stdout", Priority = ThreadPriority.AboveNormal };
        _stdinThread.Start();
        _stdoutThread.Start();
    }

    public void NotifySize(int width, int height)
    {
        if (width == _width && height == _height) return;
        Logger.I($"ffmpeg 解码尺寸切换: {_width}x{_height} -> {width}x{height}");
        _width = width;
        _height = height;
        _frameBytes = width * height * 3 / 2;
        _frame = new byte[_frameBytes];
    }

    public void Decode(ReadOnlySpan<byte> data, long ptsUs, bool config, bool keyFrame, long recvTimestamp)
    {
        if (_stopping) return;

        var copy = new byte[data.Length];
        data.CopyTo(copy);
        // 队列满说明解码跟不上：丢最旧的，保证屏幕上永远是最新画面
        while (!_queue.TryAdd(new PendingPacket(copy, copy.Length, ptsUs, config, recvTimestamp)) && !_stopping)
        {
            if (_queue.TryTake(out var dropped))
            {
                if (!dropped.IsConfig) _meta.TryDequeue(out _);
                PacketDropped?.Invoke();
                Logger.D($"解码排队过满，丢弃一包 ({dropped.Length}B)");
            }
        }
    }

    private void StdinLoop()
    {
        try
        {
            var stdin = _proc.StandardInput.BaseStream;
            // 注意：这里绝对不能因为“暂时没包”就退出。设备停在静态画面时编码器会有
            // 上百毫秒的间隔，一旦这条线程结束，ffmpeg 就再也收不到数据，整条链永久卡死
            // （现象：只出两三帧，之后 drop 每秒 +60 疯涨）。只有 _stopping 才能退出。
            while (!_stopping)
            {
                if (!_queue.TryTake(out var p, 200)) continue;

                stdin.Write(p.Data, 0, p.Length);
                stdin.Flush();
                // 与写入顺序保持一致地登记帧元数据（CSD 包不产生画面）
                if (!p.IsConfig) _meta.Enqueue(new FrameMeta(p.PtsUs, p.RecvTs, Stopwatch.GetTimestamp()));
            }
            try { stdin.Flush(); } catch { }
        }
        catch (Exception e) { if (!_stopping) Logger.E("ffmpeg 输入写入失败", e); }
    }

    private void StdoutLoop()
    {
        try
        {
            var stdout = _proc.StandardOutput.BaseStream;
            int offset = 0;
            int reads = 0;
            long total = 0;
            while (!_stopping)
            {
                int n = stdout.Read(_frame, offset, _frameBytes - offset);
                if (n <= 0) { Logger.I($"ffmpeg 输出结束(EOF)，已读 {total} 字节，当前帧偏移 {offset}/{_frameBytes}"); break; }
                total += n;
                if (++reads <= 12 || reads % 200 == 0)
                    Logger.D($"ffmpeg read #{reads}: +{n}B -> {offset + n}/{_frameBytes}");
                offset += n;
                if (offset < _frameBytes) continue;

                offset = 0;
                _meta.TryDequeue(out var m);
                Emit(m.PtsUs, m.RecvTs, m.WriteTs);
            }
        }
        catch (Exception e) { if (!_stopping) Logger.E("ffmpeg 输出读取失败", e); }
    }

    private unsafe void Emit(long ptsUs, long recvTs, long writeTs)
    {
        long outTs = Stopwatch.GetTimestamp();
        double f2ms(double ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        double q = f2ms(writeTs - recvTs), dec = f2ms(outTs - writeTs);
        _qEwma = _qEwma == 0 ? q : _qEwma * 0.9 + q * 0.1;
        _fEwma = _fEwma == 0 ? dec : _fEwma * 0.9 + dec * 0.1;
        if (++_emitCount % 120 == 0)
            Logger.I($"ffmpeg 分段: 排队={_qEwma:F1}ms ffmpeg={_fEwma:F1}ms 队列深度={_queue.Count}/{_meta.Count}");

        if (FrameReady == null) return;
        fixed (byte* p = _frame)
        {
            FrameReady.Invoke(new RawFrame
            {
                Y = (IntPtr)p,
                UV = (IntPtr)(p + _width * _height),
                YPitch = _width,
                UVPitch = _width,
                Width = _width,
                Height = _height,
                PtsUs = ptsUs,
                RecvTimestamp = recvTs,
                DecodeDoneTimestamp = Stopwatch.GetTimestamp(),
            });
        }
    }

    public void Dispose()
    {
        _stopping = true;
        try { _queue.CompleteAdding(); } catch { }
        try { if (!_proc.WaitForExit(500)) _proc.Kill(true); } catch { }
        try { _proc.Dispose(); } catch { }
        _queue.Dispose();
    }
}
