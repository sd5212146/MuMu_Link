using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Scrcpy;

/// <summary>
/// 我们自己实现的设备端服务客户端：负责拉起服务、建立三条通道、按帧拆包。
/// 数据不做二次拷贝到队列，直接在读取线程上回调，保证链路最短。
/// </summary>
public sealed class ScrcpyClient : IDisposable
{
    private const int DeviceNameLength = 64;
    private const int MaxPacketSize = 1 << 21; // 2MB，足够 4K 关键帧

    private readonly AdbManager _adb;
    private readonly string _serverJarLocal;

    private TcpClient? _video;
    private TcpClient? _audio;
    private TcpClient? _control;
    private Process? _serverProcess;
    private Process? _logcat;
    private CancellationTokenSource? _cts;
    private Task? _videoLoop;
    private Task? _audioLoop;
    private Task? _controlLoop;
    private readonly object _ctlGate = new();
    private NetworkStream? _controlStream;
    private int _forwardPort;
    private string _socketName = "";
    private string? _remoteJar;
    private readonly System.Text.StringBuilder _serverLog = new();

    private byte[] _videoBuf = Array.Empty<byte>();
    private byte[] _audioBuf = Array.Empty<byte>();
    // 视频/音频两条读取线程各自拥有独立的帧头缓冲，共用会互相覆写导致解帧错位
    private readonly byte[] _videoHeader = new byte[12];
    private readonly byte[] _audioHeader = new byte[12];

    public ScrcpyClient(AdbManager adb, string? serverJarPath = null)
    {
        _adb = adb;
        _serverJarLocal = serverJarPath ?? AppPaths.ResolveServerJar()
            ?? throw new FileNotFoundException("找不到设备端服务包 scrcpy-server");
    }

    public string? Serial { get; private set; }
    public LinkOptions? Options { get; private set; }
    public string DeviceName { get; private set; } = "";
    public int FrameWidth { get; private set; }
    public int FrameHeight { get; private set; }
    public bool ClientResizedSession { get; private set; }
    public string ActiveVideoCodecName { get; private set; } = "";
    public string ActiveAudioCodecName { get; private set; } = "";
    public bool IsRunning { get; private set; }

    /// <summary>视频包回调：buffer 只在回调期间有效（下游若要留存必须自己复制）。</summary>
    public event Action<byte[], int, long, bool, bool, long>? VideoPacket;
    public event Action<byte[], int, long, bool, long>? AudioPacket;
    public event Action<int, int>? SessionResized;
    public event Action<string?>? Stopped;

    private static long NowTimestamp => Stopwatch.GetTimestamp();
    public static double TimestampToMs(long t0, long t1) => (t1 - t0) * 1000.0 / Stopwatch.Frequency;

    public async Task StartAsync(string serial, LinkOptions options, IProgress<string>? progress = null,
                                 CancellationToken externalCt = default)
    {
        Stop();

        Serial = serial;
        Options = options;
        _cts = CancellationTokenSource.CreateLinkedTokenSource(externalCt);
        var ct = _cts.Token;

        progress?.Report("准备 adb 通道…");
        _adb.EnsureServer();

        uint scid = (uint)Random.Shared.Next(1, int.MaxValue);
        _socketName = $"scrcpy_{scid:x8}";
        _forwardPort = GetFreePort();

        progress?.Report("清理上次残留连接…");
        CleanupStaleSessions(serial);

        progress?.Report("推送设备端服务…");
        // 设备端服务退出时会自动删除自己（scrcpy 的 cleanup 机制），所以每次会话用独立文件名，避免被上一次残留的清理进程误删
        string remoteJar = $"/data/local/tmp/mumulink_{scid:x8}.jar";
        _remoteJar = remoteJar;
        _adb.Push(serial, _serverJarLocal, remoteJar);

        _adb.Forward(serial, _forwardPort, "localabstract:" + _socketName);
        Logger.I($"转发 tcp:{_forwardPort} -> localabstract:{_socketName}");
        Logger.D("当前转发列表: " + _adb.Run($"-s {serial} forward --list", 8000).StdOut.Replace("\n", " | ").Trim());

        progress?.Report("启动设备端编码服务…");
        string shellCmd = $"CLASSPATH={remoteJar} app_process / com.genymobile.scrcpy.Server " +
                          $"{LinkOptions.ServerVersion} {options.BuildServerArgLine(scid)}";
        Logger.I("设备端启动: adb -s " + serial + " shell " + shellCmd);
        _serverProcess = _adb.StartService(serial, shellCmd);
        _serverProcess.ErrorDataReceived += (_, e) =>
        {
            if (e.Data != null) { lock (_serverLog) _serverLog.AppendLine(e.Data); Logger.I("[device] " + e.Data); }
        };
        _serverProcess.OutputDataReceived += (_, e) =>
        {
            if (e.Data != null) { lock (_serverLog) _serverLog.AppendLine(e.Data); Logger.D("[device.out] " + e.Data); }
        };
        _serverProcess.BeginErrorReadLine();
        _serverProcess.BeginOutputReadLine();

        // 诊断：把设备端服务的 logcat 一并抓回本地日志，方便定位“连上就断”这类问题
        if (Logger.MinLevel <= Logger.Level.Debug)
        {
            try
            {
                _logcat = _adb.StartService(serial, "logcat -v brief -s scrcpy:V AndroidRuntime:D System.err:W");
                _logcat.ErrorDataReceived += (_, e) => { if (e.Data != null) Logger.D("[logcat] " + e.Data); };
                _logcat.OutputDataReceived += (_, e) => { if (e.Data != null) Logger.D("[logcat] " + e.Data); };
                _logcat.BeginErrorReadLine();
                _logcat.BeginOutputReadLine();
            }
            catch (Exception e) { Logger.D("logcat 采集启动失败: " + e.Message); }
        }

        // adb forward 在远端 socket 未就绪时会直接关掉本地连接，先等服务开始监听
        progress?.Report("等待设备端服务就绪…");
        await WaitForSocketReadyAsync(serial, ct).ConfigureAwait(false);

        progress?.Report("连接视频通道…");
        _video = await ConnectWithRetryAsync(ct).ConfigureAwait(false);
        Tune(_video, 1 << 20);
        Logger.I($"视频通道已连接 (远端 {(_video.Connected ? "ok" : "closed")})");

        if (options.AudioEnabled)
        {
            progress?.Report("连接音频通道…");
            _audio = await ConnectWithRetryAsync(ct).ConfigureAwait(false);
            Tune(_audio, 1 << 18);
        }

        if (options.ControlEnabled)
        {
            progress?.Report("连接控制通道…");
            _control = await ConnectWithRetryAsync(ct).ConfigureAwait(false);
            Tune(_control, 1 << 16);
        }

        IsRunning = true;
        _videoLoop = Task.Run(() => VideoLoop(ct), ct);
        if (_audio != null) _audioLoop = Task.Run(() => AudioLoop(ct), ct);
        if (_control != null) _controlLoop = Task.Run(() => ControlLoop(ct), ct);

        progress?.Report("已连接");
    }

    private static void Tune(TcpClient c, int recvBuf)
    {
        c.NoDelay = true;                       // 关掉 Nagle，小包立刻发（控制通道尤其重要）
        try { c.ReceiveBufferSize = recvBuf; } catch { }
        try { c.SendBufferSize = 1 << 16; } catch { }
    }

    private static int GetFreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    private async Task WaitForSocketReadyAsync(string serial, CancellationToken ct)
    {
        for (int i = 0; i < 120 && !ct.IsCancellationRequested; i++)
        {
            if (_serverProcess != null && _serverProcess.HasExited)
            {
                string log;
                lock (_serverLog) log = _serverLog.ToString();
                throw new InvalidOperationException("设备端服务启动失败：\n" +
                    (string.IsNullOrWhiteSpace(log) ? "code=" + _serverProcess.ExitCode : log.Trim()));
            }

            var r = await Task.Run(() => _adb.Shell(serial, $"grep -c {_socketName} /proc/net/unix", 4000), ct).ConfigureAwait(false);
            var outp = r.StdOut.Trim();
            Logger.D($"等待设备端就绪 #{i}: exit={r.ExitCode} out=[{outp}]");
            if (r.Ok && outp.Length > 0 && outp != "0" && char.IsDigit(outp[0])) return;

            await Task.Delay(150, ct).ConfigureAwait(false);
        }
        throw new InvalidOperationException("设备端服务长时间未就绪");
    }

    /// <summary>
    /// 清理上一会话（尤其是异常退出）留下的转发规则、设备端进程与 jar 文件。
    /// 残留的 listener 会让新会话连到错误的旧服务，表现为“连上就断”。
    /// </summary>
    private void CleanupStaleSessions(string serial)
    {
        try
        {
            var list = _adb.Run($"-s {serial} forward --list", 8000).StdOut;
            foreach (var line in list.Split('\n'))
            {
                var parts = line.Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length != 3 || parts[0] != serial) continue;
                if (!parts[2].Contains("scrcpy_", StringComparison.OrdinalIgnoreCase)) continue;
                _adb.RemoveForward(serial, ParseTcpPort(parts[1]));
            }
        }
        catch (Exception e) { Logger.D("清理转发规则时异常: " + e.Message); }

        try { _adb.Shell(serial, "pkill -f com.genymobile.scrcpy.Server", 6000); } catch { }
        try { _adb.Shell(serial, "rm -f /data/local/tmp/mumulink_*.jar", 6000); } catch { }
    }

    private static int ParseTcpPort(string s) =>
        s.StartsWith("tcp:", StringComparison.OrdinalIgnoreCase) && int.TryParse(s[4..], out int p) ? p : 0;

    private async Task<TcpClient> ConnectWithRetryAsync(CancellationToken ct)
    {
        Exception? last = null;
        for (int i = 0; i < 60 && !ct.IsCancellationRequested; i++)
        {
            try
            {
                var c = new TcpClient();
                await c.ConnectAsync(IPAddress.Loopback, _forwardPort).WaitAsync(TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
                // 注意：设备端按 视频/音频/控制 的顺序 accept，这里不能反复建连试探，否则会错乱
                return c;
            }
            catch (Exception e)
            {
                last = e;
            }

            if (_serverProcess != null && _serverProcess.HasExited) break;
            await Task.Delay(120, ct).ConfigureAwait(false);
        }

        string detail = _serverProcess != null && _serverProcess.HasExited
            ? $"设备端服务已退出 (code={_serverProcess.ExitCode})"
            : last?.Message ?? "unknown";
        throw new InvalidOperationException("无法连接设备端服务：" + detail);
    }

    // ---------------- 视频 ----------------

    private async Task VideoLoop(CancellationToken ct)
    {
        string? error = null;
        try
        {
            var s = _video!.GetStream();

            // 1) 设备名（send_device_meta=true 时先发 64 字节）
            var name = await ReadExactAsync(s, DeviceNameLength, ct).ConfigureAwait(false);
            Logger.I($"读到设备名 {name.Length} 字节");
            DeviceName = System.Text.Encoding.UTF8.GetString(name, 0, Array.IndexOf(name, (byte)0) < 0
                ? name.Length : Array.IndexOf(name, (byte)0)).Trim();

            // 2) 4 字节 codec id
            var cid = await ReadExactAsync(s, 4, ct).ConfigureAwait(false);
            uint codecId = ReadU32BE(cid, 0);
            if (codecId == 0 || codecId == 1) throw new InvalidOperationException("设备端禁用了视频流");
            ActiveVideoCodecName = CodecName(codecId);
            Logger.I($"视频编码: {ActiveVideoCodecName}, 设备: {DeviceName}");

            // 3) 循环读 12 字节头
            while (!ct.IsCancellationRequested)
            {
                await ReadExactAsync(s, 12, ct, _videoHeader).ConfigureAwait(false);
                uint first = ReadU32BE(_videoHeader, 0);

                if ((first & 0x8000_0000u) != 0)
                {
                    // session meta: flags | width | height
                    int w = (int)ReadU32BE(_videoHeader, 4);
                    int h = (int)ReadU32BE(_videoHeader, 8);
                    ClientResizedSession = (first & 1) != 0;
                    if (w != FrameWidth || h != FrameHeight)
                    {
                        FrameWidth = w;
                        FrameHeight = h;
                        Logger.I($"会话尺寸: {w}x{h}");
                        SessionResized?.Invoke(w, h);
                    }
                    continue;
                }

                ulong ptsFlags = ReadU64BE(_videoHeader, 0);
                int size = (int)ReadU32BE(_videoHeader, 8);
                if (size <= 0 || size > MaxPacketSize) throw new InvalidOperationException("视频包长度异常: " + size);

                Ensure(ref _videoBuf, size);
                await s.ReadExactlyAsync(_videoBuf, 0, size, ct).ConfigureAwait(false);
                long recvTs = NowTimestamp;

                bool config = (ptsFlags & (1UL << 62)) != 0;
                bool key = (ptsFlags & (1UL << 61)) != 0;
                long pts = (long)(ptsFlags & ((1UL << 61) - 1));

                VideoPacket?.Invoke(_videoBuf, size, config ? -1 : pts, config, key, recvTs);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { error = e.Message; Logger.E("视频通道中断", e); }
        finally { Finish(error ?? "视频通道结束"); }
    }

    // ---------------- 音频 ----------------

    private async Task AudioLoop(CancellationToken ct)
    {
        try
        {
            var s = _audio!.GetStream();
            var cid = await ReadExactAsync(s, 4, ct).ConfigureAwait(false);
            uint codecId = ReadU32BE(cid, 0);
            if (codecId == 0)
            {
                Logger.W("设备端禁用了音频流（系统不支持或权限不足），继续只投画面");
                _audio.Close();
                _audio = null;
                return;
            }
            if (codecId == 1) throw new InvalidOperationException("设备端音频配置错误");
            ActiveAudioCodecName = CodecName(codecId);
            Logger.I($"音频编码: {ActiveAudioCodecName}");

            while (!ct.IsCancellationRequested)
            {
                await ReadExactAsync(s, 12, ct, _audioHeader).ConfigureAwait(false);
                ulong ptsFlags = ReadU64BE(_audioHeader, 0);
                int size = (int)ReadU32BE(_audioHeader, 8);
                if (size <= 0 || size > MaxPacketSize) throw new InvalidOperationException("音频包长度异常: " + size);

                Ensure(ref _audioBuf, size);
                await s.ReadExactlyAsync(_audioBuf, 0, size, ct).ConfigureAwait(false);
                long recvTs = NowTimestamp;

                bool config = (ptsFlags & (1UL << 62)) != 0;
                long pts = (long)(ptsFlags & ((1UL << 61) - 1));
                AudioPacket?.Invoke(_audioBuf, size, config ? -1 : pts, config, recvTs);
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Logger.E("音频通道中断", e); }
    }

    // ---------------- 控制 ----------------

    private async Task ControlLoop(CancellationToken ct)
    {
        try
        {
            var s = _control!.GetStream();
            _controlStream = s;
            var one = new byte[1];
            var head = new byte[8];

            while (!ct.IsCancellationRequested)
            {
                await s.ReadExactlyAsync(one, 0, 1, ct).ConfigureAwait(false);
                switch (one[0])
                {
                    case 0: // CLIPBOARD: len(4) + utf8
                        await s.ReadExactlyAsync(head, 0, 4, ct).ConfigureAwait(false);
                        int len = (int)ReadU32BE(head, 0);
                        var txt = await ReadExactAsync(s, len, ct).ConfigureAwait(false);
                        ClipboardText = System.Text.Encoding.UTF8.GetString(txt, 0, len);
                        ClipboardUpdated?.Invoke(ClipboardText);
                        break;
                    case 1: // ACK_CLIPBOARD: sequence(8)
                        await s.ReadExactlyAsync(head, 0, 8, ct).ConfigureAwait(false);
                        break;
                    case 2: // UHID_OUTPUT: id(2) size(2) data —— 手柄震动等反馈
                        await s.ReadExactlyAsync(head, 0, 4, ct).ConfigureAwait(false);
                        int id = (int)ReadU16BE(head, 0);
                        int n = (int)ReadU16BE(head, 2);
                        var data = await ReadExactAsync(s, n, ct).ConfigureAwait(false);
                        UhidOutput?.Invoke(id, data, n);
                        break;
                    default:
                        Logger.W("未知的设备消息类型: " + one[0]);
                        break;
                }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception e) { Logger.E("控制通道中断", e); }
    }

    public string ClipboardText { get; private set; } = "";
    public event Action<string>? ClipboardUpdated;
    public event Action<int, byte[], int>? UhidOutput;

    /// <summary>发送一条控制消息（触屏/按键/虚拟手柄报文）。</summary>
    public bool SendControl(ReadOnlySpan<byte> message)
    {
        var s = _controlStream;
        if (s == null) return false;
        try
        {
            lock (_ctlGate) { s.Write(message); }
            return true;
        }
        catch (Exception e)
        {
            Logger.W("控制消息发送失败: " + e.Message);
            return false;
        }
    }

    // ---------------- 收尾 ----------------

    private void Finish(string reason)
    {
        if (!IsRunning) return;
        IsRunning = false;
        Logger.I("投屏结束: " + reason);
        try { Stopped?.Invoke(reason); } catch { }
    }

    public void Stop()
    {
        IsRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _controlStream = null; _control?.Close(); } catch { }
        try { _audio?.Close(); } catch { }
        try { _video?.Close(); } catch { }
        _control = _audio = _video = null;

        try
        {
            if (_serverProcess != null && !_serverProcess.HasExited) _serverProcess.Kill(true);
        }
        catch (Exception e) { Logger.D("结束设备端服务失败: " + e.Message); }
        try { _serverProcess?.Dispose(); } catch { }
        _serverProcess = null;
        try { if (_logcat is { HasExited: false }) _logcat.Kill(true); } catch { }
        try { _logcat?.Dispose(); } catch { }
        _logcat = null;

        if (Serial != null && _forwardPort != 0)
        {
            try { _adb.RemoveForward(Serial, _forwardPort); } catch { }
        }
        if (Serial != null && _remoteJar != null)
        {
            try { _adb.Shell(Serial, $"rm -f {_remoteJar}", 4000); } catch { }
            _remoteJar = null;
        }
        try { _cts?.Dispose(); } catch { }
        _cts = null;
    }

    public void Dispose() => Stop();

    // ---------------- 小工具 ----------------

    private static void Ensure(ref byte[] buf, int size)
    {
        if (buf.Length < size) buf = new byte[Math.Max(size, 1 << 17)];
    }

    private static async Task<byte[]> ReadExactAsync(Stream s, int count, CancellationToken ct, byte[]? into = null)
    {
        var buf = into ?? new byte[count];
        await s.ReadExactlyAsync(buf, 0, count, ct).ConfigureAwait(false);
        return buf;
    }

    private static uint ReadU16BE(byte[] b, int i) => (uint)((b[i] << 8) | b[i + 1]);
    private static uint ReadU32BE(byte[] b, int i) => ((uint)b[i] << 24) | ((uint)b[i + 1] << 16) | ((uint)b[i + 2] << 8) | b[i + 3];
    private static ulong ReadU64BE(byte[] b, int i) => ((ulong)ReadU32BE(b, i) << 32) | ReadU32BE(b, i + 4);

    private static string CodecName(uint id) => id switch
    {
        0x68323634 => "h264",
        0x68323635 => "h265",
        0x00617631 => "av1",
        0x00767038 => "vp8",
        0x00767039 => "vp9",
        0x6f707573 => "opus",
        0x00616163 => "aac",
        0x666c6163 => "flac",
        0x00726177 => "raw",
        _ => $"0x{id:x8}",
    };
}
