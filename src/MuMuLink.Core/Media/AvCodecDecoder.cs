using System.Diagnostics;
using System.Runtime.InteropServices;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Media;

/// <summary>
/// 进程内解码：直接 P/Invoke scrcpy 随包的 avcodec-63.dll（libavcodec）。
/// 每收到一包就同步 send_packet / receive_frame，中间没有 ffmpeg 子进程和管道，
/// 也就没有 ffmpeg 输入端攒的那 3 帧（约 50ms）。
/// 做法对照 scrcpy 客户端 app/src/decoder.c：alloc_context3 + LOW_DELAY + send/receive。
/// 输出只支持 8bit 4:2:0（yuv420p / nv12），其余情况抛异常由上层回落 ffmpeg。
/// </summary>
public sealed unsafe class AvCodecDecoder : IVideoDecoder
{
    private const string AvCodecDll = "avcodec-63.dll";
    private const string AvUtilDll = "avutil-61.dll";

    // 都不是错误，只是"现在没有帧可取"
    private const int AVERROR_EAGAIN = -11;
    private const int AVERROR_EOF = -541348677; // FFERRTAG('E','O','F',' ')

    private const int AV_PIX_FMT_YUV420P = 0;
    private const int AV_PIX_FMT_NV12 = 23;

    // ---- AVPacket / AVFrame 的稳定前缀布局（64 位）----
    // AVPacket: buf(0) pts(8) dts(16) data(24) size(32) ...
    private const int PKT_DATA = 24;
    // AVFrame: data[8](0) linesize[8](64) extended_data(96) width(104) height(108) nb_samples(112) format(116)
    private const int FRM_DATA = 0;
    private const int FRM_LINESIZE = 64;
    private const int FRM_WIDTH = 104;
    private const int FRM_HEIGHT = 108;
    private const int FRM_FORMAT = 116;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string? lpPathName);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr avcodec_find_decoder_by_name([MarshalAs(UnmanagedType.LPUTF8Str)] string name);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr avcodec_alloc_context3(IntPtr codec);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int avcodec_open2(IntPtr ctx, IntPtr codec, IntPtr options);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int avcodec_send_packet(IntPtr ctx, IntPtr pkt);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int avcodec_receive_frame(IntPtr ctx, IntPtr frame);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void avcodec_free_context(ref IntPtr ctx);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr av_packet_alloc();

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_packet_free(ref IntPtr pkt);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_packet_unref(IntPtr pkt);

    [DllImport(AvCodecDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int av_new_packet(IntPtr pkt, int size);

    [DllImport(AvUtilDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern IntPtr av_frame_alloc();

    [DllImport(AvUtilDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_frame_free(ref IntPtr frame);

    [DllImport(AvUtilDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_frame_unref(IntPtr frame);

    [DllImport(AvUtilDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int av_opt_set_int(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, long val, int flags);

    [DllImport(AvUtilDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern int av_opt_set(IntPtr obj, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, [MarshalAs(UnmanagedType.LPUTF8Str)] string val, int flags);

    [DllImport(AvUtilDll, CallingConvention = CallingConvention.Cdecl)]
    private static extern void av_log_set_level(int level);

    private readonly object _gate = new();
    private readonly Queue<FrameMeta> _pending = new();
    private IntPtr _ctx, _pkt, _frame;
    private byte* _uv;
    private long _uvSize;
    private int _width, _height;
    private volatile bool _stopping;
    private bool _errLogged;

    // 分段计时（只用于日志诊断）
    private double _waitEwma, _decEwma;
    private long _emitCount;

    public string BackendName => "avcodec-inproc";
    public string CodecImpl { get; }
    public event Action<RawFrame>? FrameReady;
    public event Action? PacketDropped;

    private readonly record struct FrameMeta(long PtsUs, long RecvTs);

    public AvCodecDecoder(string codecName, int width, int height)
    {
        _width = width;
        _height = height;

        string dir = AppPaths.ResolveAvCodecDir()
            ?? throw new FileNotFoundException("找不到 avcodec-63.dll（scrcpy 运行库）");
        // avcodec-63.dll 依赖同目录的 avutil-61.dll：先把这个目录放进 DLL 搜索路径，
        // 再按完整路径显式加载（单文件发布时仅靠 SetDllDirectory，DllImport 的探测
        // 不会去这个目录里找，会报 Dll was not found 而回落 ffmpeg）。加载过之后
        // 下面的 DllImport 按文件名就能直接命中已加载的模块。
        SetDllDirectory(dir);
        NativeLibrary.Load(Path.Combine(dir, "avutil-61.dll"));
        NativeLibrary.Load(Path.Combine(dir, "avcodec-63.dll"));
        av_log_set_level(-8); // AV_LOG_QUIET

        IntPtr codec = IntPtr.Zero;
        string found = "";
        foreach (var name in CandidateNames(codecName))
        {
            codec = avcodec_find_decoder_by_name(name);
            if (codec != IntPtr.Zero) { found = name; break; }
        }
        if (codec == IntPtr.Zero) throw new NotSupportedException($"avcodec 里没有 {codecName} 解码器");
        CodecImpl = found;

        _ctx = avcodec_alloc_context3(codec);
        if (_ctx == IntPtr.Zero) throw new OutOfMemoryException("avcodec_alloc_context3 失败");

        // 单线程 + low_delay：禁止解码器为了多线程缓存几帧
        int r1 = av_opt_set_int(_ctx, "threads", 1, 0);
        int r2 = av_opt_set(_ctx, "flags", "+low_delay", 0);
        Logger.D($"avcodec: {found} 选项 threads={r1} low_delay={r2}");

        int ret = avcodec_open2(_ctx, codec, IntPtr.Zero);
        if (ret < 0)
        {
            avcodec_free_context(ref _ctx);
            throw new InvalidOperationException($"avcodec_open2 失败 ({ret})");
        }

        _pkt = av_packet_alloc();
        _frame = av_frame_alloc();
        if (_pkt == IntPtr.Zero || _frame == IntPtr.Zero)
        {
            Dispose();
            throw new OutOfMemoryException("av_packet_alloc/av_frame_alloc 失败");
        }
    }

    private static string[] CandidateNames(string codecName) => codecName.Trim().ToLowerInvariant() switch
    {
        "h264" => new[] { "h264" },
        "h265" or "hevc" => new[] { "hevc" },
        "av1" => new[] { "libdav1d", "av1" },
        _ => new[] { codecName },
    };

    public void NotifySize(int width, int height)
    {
        if (width > 0 && height > 0) { _width = width; _height = height; }
    }

    public void Decode(ReadOnlySpan<byte> data, long ptsUs, bool config, bool keyFrame, long recvTimestamp)
    {
        if (_stopping) return;

        lock (_gate)
        {
            if (_stopping || _ctx == IntPtr.Zero) return;
            if (data.Length <= 0) return;

            long t0 = Stopwatch.GetTimestamp();
            long recvTs = recvTimestamp;

            int ret = Send(data);

            if (ret == AVERROR_EAGAIN)
            {
                // 解码器还欠着上一包的输出：先把帧收干净再重发一次
                long fallbackRecv = _pending.Count > 0 ? _pending.Peek().RecvTs : recvTimestamp;
                Drain(t0, fallbackRecv);
                ret = Send(data);
            }

            if (ret < 0)
            {
                if (ret != AVERROR_EAGAIN)
                {
                    if (!config) PacketDropped?.Invoke();
                    FailOnce("send_packet", ret);
                }
                return;
            }

            if (!config) _pending.Enqueue(new FrameMeta(ptsUs, recvTimestamp));
            Drain(t0, recvTs);
        }
    }

    private int Send(ReadOnlySpan<byte> data)
    {
        int ret = av_new_packet(_pkt, data.Length);
        if (ret < 0) return ret;
        IntPtr dst = *(IntPtr*)((byte*)_pkt + PKT_DATA);
        data.CopyTo(new Span<byte>((void*)dst, data.Length));
        ret = avcodec_send_packet(_ctx, _pkt);
        av_packet_unref(_pkt);
        return ret;
    }

    private void Drain(long t0, long recvTsFallback)
    {
        for (;;)
        {
            int ret = avcodec_receive_frame(_ctx, _frame);
            if (ret == AVERROR_EAGAIN || ret == AVERROR_EOF) break;
            if (ret < 0)
            {
                if (_pending.Count > 0) _pending.Dequeue();
                FailOnce("receive_frame", ret);
                break;
            }

            long doneTs = Stopwatch.GetTimestamp();
            byte* fp = (byte*)_frame;
            IntPtr yPtr = *(IntPtr*)(fp + FRM_DATA + 0);
            IntPtr uPtr = *(IntPtr*)(fp + FRM_DATA + 8);
            IntPtr vPtr = *(IntPtr*)(fp + FRM_DATA + 16);
            int lsY = *(int*)(fp + FRM_LINESIZE + 0);
            int lsU = *(int*)(fp + FRM_LINESIZE + 4);
            int lsV = *(int*)(fp + FRM_LINESIZE + 8);
            int fw = *(int*)(fp + FRM_WIDTH);
            int fh = *(int*)(fp + FRM_HEIGHT);
            int fmt = *(int*)(fp + FRM_FORMAT);

            bool hasMeta = _pending.Count > 0;
            FrameMeta meta = hasMeta ? _pending.Dequeue() : new FrameMeta(0, recvTsFallback);

            if (fw > 0 && fh > 0 && fw != _width) _width = fw;
            if (fw > 0 && fh > 0 && fh != _height) _height = fh;

            Emit(yPtr, uPtr, vPtr, lsY, lsU, lsV, fw, fh, fmt, in meta, hasMeta, recvTsFallback, t0, doneTs);
            av_frame_unref(_frame);
        }
    }

    private void Emit(IntPtr yPtr, IntPtr uPtr, IntPtr vPtr, int lsY, int lsU, int lsV,
                      int w, int h, int fmt, in FrameMeta meta, bool hasMeta, long recvTsFallback, long t0, long doneTs)
    {
        if (w <= 0 || h <= 0 || (w & 1) != 0 || (h & 1) != 0) { FailOnce("bad_size", w); return; }

        IntPtr yBase = NormalizePlane(yPtr, lsY, h, out int yPitch);

        IntPtr uvBase;
        int uvPitch;
        if (fmt == AV_PIX_FMT_YUV420P)
        {
            int hh = h / 2;
            IntPtr uBase = NormalizePlane(uPtr, lsU, hh, out int uPitch);
            IntPtr vBase = NormalizePlane(vPtr, lsV, hh, out int vPitch);
            EnsureUv(w, h);
            if (_uv == null) return;
            int hw = w / 2;
            byte* o = _uv;
            for (int y = 0; y < hh; y++)
            {
                byte* ur = (byte*)uBase + (long)y * uPitch;
                byte* vr = (byte*)vBase + (long)y * vPitch;
                byte* orow = o + (long)y * w;
                for (int x = 0; x < hw; x++)
                {
                    orow[x * 2] = ur[x];
                    orow[x * 2 + 1] = vr[x];
                }
            }
            uvBase = (IntPtr)_uv;
            uvPitch = w;
        }
        else if (fmt == AV_PIX_FMT_NV12)
        {
            int hh = h / 2;
            uvBase = NormalizePlane(uPtr, lsU, hh, out uvPitch);
        }
        else
        {
            FailOnce("pix_fmt", fmt);
            return;
        }

        // 分段计时
        double f2ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        double d = f2ms(doneTs - t0);
        _decEwma = _decEwma == 0 ? d : _decEwma * 0.9 + d * 0.1;
        if (hasMeta)
        {
            double wait = Math.Max(0, f2ms(t0 - meta.RecvTs));
            _waitEwma = _waitEwma == 0 ? wait : _waitEwma * 0.9 + wait * 0.1;
        }
        if (++_emitCount % 120 == 0)
            Logger.I($"avcodec 分段: 解码={_decEwma:F1}ms 排队={_waitEwma:F1}ms 待取帧={_pending.Count}");

        var cb = FrameReady;
        if (cb == null) return;
        cb.Invoke(new RawFrame
        {
            Y = yBase,
            UV = uvBase,
            YPitch = yPitch,
            UVPitch = uvPitch,
            Width = w,
            Height = h,
            PtsUs = hasMeta ? meta.PtsUs : 0,
            RecvTimestamp = hasMeta ? meta.RecvTs : recvTsFallback,
            DecodeDoneTimestamp = doneTs,
        });
    }

    /// <summary>把可能为上/下翻转的 linesize 归一化成"从首行起、正步长"。</summary>
    private static IntPtr NormalizePlane(IntPtr p, int linesize, int rows, out int pitch)
    {
        if (linesize < 0)
        {
            pitch = -linesize;
            return IntPtr.Add(p, linesize * (rows - 1));
        }
        pitch = linesize;
        return p;
    }

    private void EnsureUv(int w, int h)
    {
        long need = (long)w * h / 2;
        if (_uv != null && need <= _uvSize) return;
        if (_uv != null) NativeMemory.Free(_uv);
        _uv = (byte*)NativeMemory.Alloc((nuint)Math.Max(need, 1));
        _uvSize = need;
    }

    private void FailOnce(string what, int code)
    {
        if (_errLogged) return;
        _errLogged = true;
        Logger.W($"avcodec {what} 失败: {code}");
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_stopping) return;
            _stopping = true;
            _pending.Clear();
            try { if (_frame != IntPtr.Zero) { IntPtr f = _frame; av_frame_free(ref f); _frame = IntPtr.Zero; } } catch { }
            try { if (_pkt != IntPtr.Zero) { IntPtr p = _pkt; av_packet_free(ref p); _pkt = IntPtr.Zero; } } catch { }
            try { if (_ctx != IntPtr.Zero) avcodec_free_context(ref _ctx); } catch { }
        }
        if (_uv != null)
        {
            NativeMemory.Free(_uv);
            _uv = null;
            _uvSize = 0;
        }
    }
}
