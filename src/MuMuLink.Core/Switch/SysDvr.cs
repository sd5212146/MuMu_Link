using System.Net;
using System.Net.Sockets;
using System.Text;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Switch;

/// <summary>
/// 一台运行了 SysDVR 的 Nintendo Switch（网络/TCP Bridge 模式）。
/// 广播包格式: "SysDVR|6.3|03|" + 序列号 + '\0'（按 '|' 拆成 4 段）。
/// </summary>
public sealed class SysDvrDevice
{
    public string Host { get; init; } = "";
    public string Version { get; init; } = "";
    public string Protocol { get; init; } = "";
    public string Serial { get; init; } = "";
    /// <summary>手动填的 IP（没有经过广播，协议版本要到握手时才知道）。</summary>
    public bool IsManual { get; init; }

    /// <summary>SysDVR 客户端只兼容协议 02 / 03。</summary>
    public bool IsProtocolSupported => IsManual || Protocol is "02" or "03";

    public static SysDvrDevice? TryParse(string advertisement, string host)
    {
        try
        {
            int nul = advertisement.IndexOf('\0');
            if (nul >= 0) advertisement = advertisement[..nul];
            var parts = advertisement.Split('|');
            if (parts.Length < 4 || parts[0] != "SysDVR") return null;
            if (parts[2].Length != 2) return null;
            return new SysDvrDevice
            {
                Host = host,
                Version = parts[1],
                Protocol = parts[2],
                Serial = parts[3],
            };
        }
        catch
        {
            return null;
        }
    }

    public static SysDvrDevice Manual(string host) => new()
    {
        Host = host,
        Version = "",
        Protocol = "",
        Serial = "",
        IsManual = true,
    };

    public override string ToString()
    {
        if (IsManual) return Host;
        string ver = Version.Length > 0 ? $"SysDVR {Version}" : "SysDVR";
        return string.IsNullOrEmpty(Serial) ? $"{ver} · {Host}" : $"{ver} · {Serial} · {Host}";
    }
}

/// <summary>
/// 监听 UDP 19999 的 SysDVR 广播，发现局域网里的 Switch。
/// 注意同一台 PC 上只能有一个程序占用 19999（官方 SysDVR 客户端开着时这里会绑定失败）。
/// </summary>
public sealed class SysDvrScanner : IDisposable
{
    public const int DiscoveryPort = 19999;

    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Task? _loop;
    private readonly HashSet<string> _seen = new();

    public event Action<SysDvrDevice>? DeviceFound;
    public event Action<string>? Failed;

    public void Start()
    {
        Stop();
        _seen.Clear();
        try
        {
            var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, DiscoveryPort));
            _udp = udp;
            _cts = new CancellationTokenSource();
            var ct = _cts.Token;
            _loop = Task.Run(() => ReceiveLoopAsync(udp, ct));
        }
        catch (Exception e)
        {
            Logger.W("SysDVR 广播监听启动失败: " + e.Message);
            Failed?.Invoke(e.Message);
        }
    }

    public void Stop()
    {
        try { _cts?.Cancel(); } catch { }
        try { _udp?.Dispose(); } catch { }
        _udp = null;
        _cts?.Dispose();
        _cts = null;
        _loop = null;
    }

    private async Task ReceiveLoopAsync(UdpClient udp, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var r = await udp.ReceiveAsync(ct).ConfigureAwait(false);
                string host = (r.RemoteEndPoint?.Address?.MapToIPv4()?.ToString()) ?? "";
                if (host.Length == 0) continue;
                string text = Encoding.UTF8.GetString(r.Buffer);
                var dev = SysDvrDevice.TryParse(text, host);
                if (dev == null) continue;
                if (!_seen.Add(host)) continue;
                Logger.I($"发现 SysDVR 设备: {dev}");
                DeviceFound?.Invoke(dev);
            }
        }
        catch (OperationCanceledException) { }
        catch (ObjectDisposedException) { }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
            {
                Logger.W("SysDVR 广播监听中断: " + e.Message);
                Failed?.Invoke(e.Message);
            }
        }
    }

    public void Dispose() => Stop();
}

/// <summary>
/// SysDVR 网络（TCP Bridge）客户端：连接控制台 9911（视频）/ 9922（音频），
/// 走与官方客户端一致的握手 + 18 字节包头协议。
/// 视频流为 1280×720 H.264 Annex-B（单 NAL，或 IDR 前附 SPS/PPS），音频为 16bit PCM 48kHz 立体声。
/// </summary>
public sealed class SysDvrClient : IDisposable
{
    public const int VideoPort = 9911;
    public const int AudioPort = 9922;
    public const int VideoWidth = 1280;
    public const int VideoHeight = 720;
    public const int AudioSampleRate = 48000;
    public const int AudioChannels = 2;

    private const int MaxPayloadSize = 0x54000;
    private const int MaxTransferSize = MaxPayloadSize + 18;
    private const uint PacketMagic = 0xCCCCCCCC;
    private const int HeaderSize = 18;
    private const int HelloSize = 10;
    private const int RequestSize = 16;
    private const uint RequestMagic = 0xAAAAAAAA;
    private const uint HandshakeOk = 6;

    private const byte MetaVideo = 1 << 0;
    private const byte MetaAudio = 1 << 1;
    private const byte MetaHash = 1 << 3;
    private const byte MetaError = 1 << 5;

    // 控制台固定输出的越狱/编码参数集（SysDVR 源码 capture.c 中的静态常量）
    private static readonly byte[] Sps = { 0x00, 0x00, 0x00, 0x01, 0x67, 0x64, 0x0C, 0x20, 0xAC, 0x2B, 0x40, 0x28, 0x02, 0xDD, 0x35, 0x01, 0x0D, 0x01, 0xE0, 0x80 };
    private static readonly byte[] Pps = { 0x00, 0x00, 0x00, 0x01, 0x68, 0xEE, 0x3C, 0xB0 };

    private Socket? _videoSock;
    private Socket? _audioSock;
    private CancellationTokenSource? _cts;
    private byte[] _injectBuf = new byte[MaxTransferSize + 64];
    private bool _videoStarted;
    private int _stopping;

    public bool IsRunning { get; private set; }
    public bool AudioRunning { get; private set; }
    public string Host { get; private set; } = "";
    public string Serial { get; private set; } = "";
    public string Version { get; private set; } = "";
    public string Protocol { get; private set; } = "";

    // 与 ScrcpyClient 保持同样的对外形状，LinkSession 里可以统一访问
    public string DeviceName => "Nintendo Switch";
    public int FrameWidth => VideoWidth;
    public int FrameHeight => VideoHeight;
    public string ActiveVideoCodecName => "h264";

    public event Action<byte[], int, long, bool, bool, long>? VideoPacket;
    public event Action<byte[], int, long, long>? AudioPacket;
    public event Action<string?>? Disconnected;

    public async Task StartAsync(string host, bool audioEnabled, IProgress<string>? progress, CancellationToken ct,
                                 string? serial = null, string? version = null)
    {
        Stop();
        Volatile.Write(ref _stopping, 0);
        Host = host;
        Serial = serial ?? "";
        Version = version ?? "";

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _cts = cts;
        var token = cts.Token;

        try
        {
            // 视频通道（必须成功）
            progress?.Report("正在连接视频端口 9911…");
            _videoSock = await ConnectSocketAsync(host, VideoPort, token).ConfigureAwait(false);
            Protocol = await HandshakeAsync(_videoSock, isVideo: true, token).ConfigureAwait(false);

            // 音频通道（失败不影响画面）
            if (audioEnabled)
            {
                try
                {
                    progress?.Report("正在连接音频端口 9922…");
                    var a = await ConnectSocketAsync(host, AudioPort, token).ConfigureAwait(false);
                    await HandshakeAsync(a, isVideo: false, token).ConfigureAwait(false);
                    _audioSock = a;
                }
                catch (Exception e)
                {
                    Logger.W("SysDVR 音频通道连接失败，仅投画面: " + e.Message);
                    _audioSock = null;
                }
            }
        }
        catch
        {
            Stop();
            throw;
        }

        AudioRunning = _audioSock != null;

        IsRunning = true;
        _videoStarted = false;
        Logger.I($"SysDVR 已连接 {host} (协议 {Protocol}{(Version.Length > 0 ? "，SysDVR " + Version : "")})，音频={(AudioRunning ? "开" : "关")}");

        _ = Task.Run(() => RunChannelAsync(_videoSock, isVideo: true, token));
        if (_audioSock != null)
            _ = Task.Run(() => RunChannelAsync(_audioSock, isVideo: false, token));
    }

    public void Stop()
    {
        Volatile.Write(ref _stopping, 1);
        IsRunning = false;
        AudioRunning = false;
        try { _cts?.Cancel(); } catch { }
        try { _videoSock?.Dispose(); } catch { }
        try { _audioSock?.Dispose(); } catch { }
        _videoSock = null;
        _audioSock = null;
        _cts?.Dispose();
        _cts = null;
        _videoStarted = false;
    }

    public void Dispose() => Stop();

    // ---------------- 连接与握手 ----------------

    private static async Task<Socket> ConnectSocketAsync(string host, int port, CancellationToken ct)
    {
        Exception? last = null;
        for (int attempt = 1; attempt <= 4; attempt++)
        {
            if (ct.IsCancellationRequested) throw new OperationCanceledException(ct);
            var sock = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            try
            {
                sock.NoDelay = true;
                sock.ReceiveBufferSize = MaxTransferSize;
                sock.SendTimeout = 2000;
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(2500);
                await sock.ConnectAsync(host, port, timeoutCts.Token).ConfigureAwait(false);
                if (sock.Connected) return sock;
                last = new SocketException((int)SocketError.NotConnected);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                try { sock.Dispose(); } catch { }
                throw;
            }
            catch (Exception e)
            {
                last = e;
                try { sock.Dispose(); } catch { }
            }

            if (attempt < 4)
            {
                try { await Task.Delay(900, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { throw; }
            }
        }
        throw new SocketException((int)SocketError.TimedOut,
            $"连接 {host}:{port} 失败: {last?.Message}");
    }

    private static async Task<string> HandshakeAsync(Socket sock, bool isVideo, CancellationToken ct)
    {
        var hello = new byte[HelloSize];
        if (!await ReadExactAsync(sock, hello, 0, hello.Length, ct).ConfigureAwait(false))
            throw new IOException("读取握手 hello 失败（连接被关闭）");

        string helloStr = Encoding.ASCII.GetString(hello);
        if (!helloStr.StartsWith("SysDVR|", StringComparison.Ordinal) || hello[9] != 0)
            throw new InvalidDataException("对方不是 SysDVR 服务（握手 hello 格式不对）");
        char hi = (char)hello[7], lo = (char)hello[8];
        if (!char.IsAsciiDigit(hi) || !char.IsAsciiDigit(lo))
            throw new InvalidDataException("SysDVR 握手版本格式不对");
        string proto = new string(new[] { hi, lo });
        if (proto is not ("02" or "03"))
            throw new NotSupportedException($"SysDVR 协议版本 {proto} 不受支持（需要 02/03，请更新 Switch 上的 SysDVR）");

        // 请求体 16 字节（小端，packed）：
        // u32 Magic | u16 ProtoVer(ASCII 两字符) | u8 MetaFlags | u8 VideoFlags | u8 AudioBatching | u8 FeatureFlags | u8[6] Reserved
        var req = new byte[RequestSize];
        BitConverter.TryWriteBytes(req.AsSpan(0, 4), RequestMagic);
        ushort verCode = (ushort)(proto[0] | (proto[1] << 8));   // 内存里必须是 '0' '3' 两个字符
        BitConverter.TryWriteBytes(req.AsSpan(4, 2), verCode);
        req[6] = isVideo ? MetaVideo : MetaAudio;
        req[7] = isVideo ? (byte)(1 << 1) : (byte)0;   // InjectPPSSPS：让控制台在开头/定期往 IDR 前注入 SPS+PPS
        req[8] = 0;   // AudioBatching = 0（最低延迟，每包 0x1000 字节）
        req[9] = 0;   // FeatureFlags：不关屏、不要内存诊断

        if (!await SendAllAsync(sock, req, 0, req.Length, ct).ConfigureAwait(false))
            throw new IOException("发送握手请求失败");

        int respSize = proto == "03" ? 72 : 4;
        var resp = new byte[respSize];
        if (!await ReadExactAsync(sock, resp, 0, respSize, ct).ConfigureAwait(false))
            throw new IOException("读取握手响应失败（连接被关闭）");

        uint code = BitConverter.ToUInt32(resp, 0);
        if (code != HandshakeOk)
            throw new InvalidOperationException($"SysDVR 握手被拒绝：{HandshakeCodeText(code)} (code {code})");
        return proto;
    }

    private static string HandshakeCodeText(uint code) => code switch
    {
        0 => "未知失败",
        1 => "协议版本不一致（PC 与 Switch 上的 SysDVR 版本不匹配）",
        2 => "参数无效",
        3 => "包长度不对",
        4 => "元数据无效",
        5 => "魔术字不对",
        7 => "通道类型不匹配",
        _ => "未知错误",
    };

    // ---------------- 收包循环 ----------------

    private async Task RunChannelAsync(Socket sock, bool isVideo, CancellationToken ct)
    {
        var header = new byte[HeaderSize];
        var payload = new byte[MaxTransferSize];
        bool inSync = true;
        string? reason = null;

        try
        {
            while (!ct.IsCancellationRequested)
            {
                if (!inSync)
                {
                    if (!await ResyncAsync(sock, ct).ConfigureAwait(false))
                    {
                        reason = "连接已关闭";
                        break;
                    }
                    if (!await ReadExactAsync(sock, header, 4, HeaderSize - 4, ct).ConfigureAwait(false))
                    {
                        reason = "连接已关闭";
                        break;
                    }
                    BitConverter.TryWriteBytes(header.AsSpan(0, 4), PacketMagic);
                    inSync = true;
                }
                else
                {
                    if (!await ReadExactAsync(sock, header, 0, HeaderSize, ct).ConfigureAwait(false))
                    {
                        reason = "Switch 断开了连接";
                        break;
                    }
                }

                uint magic = BitConverter.ToUInt32(header, 0);
                int dataSize = BitConverter.ToInt32(header, 4);
                ulong ts = BitConverter.ToUInt64(header, 8);
                byte flags = header[16];
                long recvTs = System.Diagnostics.Stopwatch.GetTimestamp();

                if (magic != PacketMagic || dataSize < 0 || dataSize > MaxTransferSize)
                {
                    // 包头对不上（控制台侧偶尔会丢包），进入逐字节重同步
                    Logger.W($"SysDVR {(isVideo ? "视频" : "音频")} 包头失步 (magic=0x{magic:X8}, size={dataSize})，重同步");
                    inSync = false;
                    continue;
                }

                if (dataSize > 0)
                {
                    if (!await ReadExactAsync(sock, payload, 0, dataSize, ct).ConfigureAwait(false))
                    {
                        reason = "连接已关闭";
                        break;
                    }
                }

                if ((flags & MetaError) != 0)
                {
                    LogErrorPacket(payload, dataSize, isVideo);
                    continue;
                }

                if (isVideo)
                {
                    if (dataSize <= 0) continue;
                    if ((flags & MetaHash) != 0) continue;   // 我们没开 hash，遇到 Replay 包直接丢
                    if ((flags & MetaVideo) == 0) continue;
                    HandleVideoPacket(payload, dataSize, ts, recvTs);
                }
                else
                {
                    if (dataSize <= 0) continue;
                    if ((flags & MetaAudio) == 0) continue;
                    AudioPacket?.Invoke(payload, dataSize, (long)ts, recvTs);
                }
            }
        }
        catch (Exception e)
        {
            if (!ct.IsCancellationRequested)
            {
                reason = e.Message;
                Logger.W($"SysDVR {(isVideo ? "视频" : "音频")} 读取异常: {e.Message}");
            }
        }
        finally
        {
            if (isVideo)
            {
                bool wasRunning = IsRunning;
                if (!ct.IsCancellationRequested || Volatile.Read(ref _stopping) == 0)
                {
                    IsRunning = false;
                    if (wasRunning && Volatile.Read(ref _stopping) == 0)
                    {
                        Logger.W("SysDVR 视频连接结束: " + (reason ?? "未知原因"));
                        Disconnected?.Invoke(reason ?? "连接已关闭");
                    }
                }
            }
            else
            {
                AudioRunning = false;
                if (!ct.IsCancellationRequested && Volatile.Read(ref _stopping) == 0)
                    Logger.W("SysDVR 音频连接结束: " + (reason ?? "未知原因"));
            }
        }
    }

    private static void LogErrorPacket(byte[] buf, int len, bool isVideo)
    {
        if (len < 32)
        {
            Logger.W($"SysDVR {(isVideo ? "视频" : "音频")} 错误包长度不足 ({len})");
            return;
        }
        uint type = BitConverter.ToUInt32(buf, 0);
        uint code = BitConverter.ToUInt32(buf, 4);
        ulong c1 = BitConverter.ToUInt64(buf, 8);
        ulong c2 = BitConverter.ToUInt64(buf, 16);
        string desc = type switch
        {
            1 => $"视频采集失败（错误 0x{code:x}，请求大小 0x{c1:x}，常见于没有游戏在运行或 IDR 帧超出缓冲）",
            2 or 3 => $"音频采集失败（错误 0x{code:x}，请求大小 0x{c1:x}）",
            4 => $"grc 视频初始化失败（0x{code:x}）",
            5 => $"grc 音频初始化失败（0x{code:x}）",
            _ => $"未知错误类型 {type}（0x{code:x}）",
        };
        Logger.W("SysDVR " + desc + $" ctx2={c2}");
    }

    private static async Task<bool> ReadExactAsync(Socket sock, byte[] buf, int offset, int count, CancellationToken ct)
    {
        try
        {
            while (count > 0)
            {
                int r = await sock.ReceiveAsync(new Memory<byte>(buf, offset, count), SocketFlags.None, ct).ConfigureAwait(false);
                if (r <= 0) return false;
                offset += r;
                count -= r;
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (ObjectDisposedException) { return false; }
        catch (SocketException) { return false; }
    }

    private static async Task<bool> SendAllAsync(Socket sock, byte[] buf, int offset, int count, CancellationToken ct)
    {
        try
        {
            while (count > 0)
            {
                int n = await sock.SendAsync(new ReadOnlyMemory<byte>(buf, offset, count), SocketFlags.None, ct).ConfigureAwait(false);
                if (n <= 0) return false;
                offset += n;
                count -= n;
            }
            return true;
        }
        catch (OperationCanceledException) { return false; }
        catch (ObjectDisposedException) { return false; }
        catch (SocketException) { return false; }
    }

    /// <summary>逐字节读到连续 4 个 0xCC（包头魔术字）为止。</summary>
    private static async Task<bool> ResyncAsync(Socket sock, CancellationToken ct)
    {
        var one = new byte[1];
        int counter = 0;
        while (!ct.IsCancellationRequested)
        {
            if (!await ReadExactAsync(sock, one, 0, 1, ct).ConfigureAwait(false)) return false;
            if (one[0] == 0xCC)
            {
                if (++counter == 4) return true;
            }
            else counter = 0;
        }
        return false;
    }

    // ---------------- 视频包处理 ----------------

    private void HandleVideoPacket(byte[] buf, int len, ulong ts, long recvTs)
    {
        bool hasSps = false, hasPps = false, hasIdr = false, hasVcl = false;

        // 扫描 Annex-B 起始码（3 字节或 4 字节）后面的 NAL 类型
        int i = 0;
        while (i + 2 < len)
        {
            if (buf[i] != 0 || buf[i + 1] != 0) { i++; continue; }
            int nalStart;
            if (buf[i + 2] == 1) nalStart = i + 3;
            else if (buf[i + 2] == 0 && i + 3 < len && buf[i + 3] == 1) nalStart = i + 4;
            else { i++; continue; }
            if (nalStart >= len) break;
            int type = buf[nalStart] & 0x1F;
            if (type == 7) hasSps = true;
            else if (type == 8) hasPps = true;
            else if (type == 5) { hasIdr = true; hasVcl = true; }
            else if (type is >= 1 and <= 4) hasVcl = true;
            i = nalStart;
        }

        if (!_videoStarted)
        {
            // 连接建立后的头几包可能是 P 帧（没有参考帧解不出来），等第一个 IDR 再开始送流。
            // 控制台保证连接后首包会带 SPS+PPS，但那个包也可能不是 IDR，所以这里补齐参数集。
            if (!hasIdr) return;
            _videoStarted = true;

            if (hasSps && hasPps)
            {
                VideoPacket?.Invoke(buf, len, (long)ts, false, true, recvTs);
                return;
            }
            int total = 0;
            if (!hasSps) { Buffer.BlockCopy(Sps, 0, _injectBuf, total, Sps.Length); total += Sps.Length; }
            if (!hasPps) { Buffer.BlockCopy(Pps, 0, _injectBuf, total, Pps.Length); total += Pps.Length; }
            if (total + len > _injectBuf.Length) return;
            Buffer.BlockCopy(buf, 0, _injectBuf, total, len);
            VideoPacket?.Invoke(_injectBuf, total + len, (long)ts, false, true, recvTs);
            return;
        }

        // 已有解码器：只有「整包没有任何 VCL NAL」的纯参数集包才算 config，
        // 带 SPS/PPS 的 IDR 仍是普通关键帧包（否则 AvCodecDecoder 的帧元数据队列会错位）。
        bool config = !hasVcl;
        VideoPacket?.Invoke(buf, len, (long)ts, config, hasIdr, recvTs);
    }
}
