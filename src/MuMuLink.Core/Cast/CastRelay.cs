using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Cast;

/// <summary>
/// 投送转播（PC → 安卓电视 / 安卓便携屏）。PC 端在电脑上开一个极简的局域网服务：
///   TCP 27184：接收端 App 连进来后，把当前投屏会话的原始视频包（Annex-B，H.264/H.265）和
///              解码好的 PCM（48kHz/2ch/16bit）原样转发给接收端，由接收端自己用 MediaCodec 硬解上屏。
///              视频不解码不重编，所以电脑几乎零额外开销，也不挑视频来源（安卓掌机 / Switch 都行）。
///   UDP 27185：局域网自动发现。接收端广播 "MUMULINK_CAST_DISCOVER"，服务端单播回
///              "MUMULINK_CAST 1 &lt;tcp端口&gt; &lt;电脑名base64&gt;"。
///
/// 线上格式（TCP，全部大端）：
///   每帧 = [4 字节负载长度][1 字节类型][负载]
///   类型 0 = 视频参数集（Annex-B 的 VPS/SPS/PPS 拼在一起，给 MediaCodec 当 csd-0）
///   类型 1 = 关键帧（Annex-B 访问单元）  类型 2 = 普通帧
///   类型 3 = 音频 PCM（s16le 48kHz 立体声，任意长度，按写入顺序播放）
///   类型 5 = 流信息（UTF-8 JSON）：{"proto":"mumucast","v":1,"name":"电脑名","codec":"hevc|avc|av1|none",
///                                "w":960,"h":640,"fps":60,"audio":true}
/// 连接建立时立刻发一次类型 5（没有会话时 codec="none"），会话开始/分辨率变化/结束时都会再发。
/// 源编码器通常 10 秒才出一个关键帧，为了新接入的接收端不用干等，服务端缓存“从最近关键帧到当前”
/// 的整个 GOP；新设备一连上就先补发这段（接收端会快速解码追上实时画面），然后再接上直播流。
/// </summary>
public sealed class CastRelay : IDisposable
{
    public const int DefaultTcpPort = 27184;
    public const int DefaultUdpPort = 27185;
    public const int AudioSampleRate = 48000;
    public const int AudioChannels = 2;

    private const string DiscoverRequest = "MUMULINK_CAST_DISCOVER";
    private const string DiscoverReplyPrefix = "MUMULINK_CAST 1";
    private const byte PktCsd = 0, PktKey = 1, PktDelta = 2, PktPcm = 3, PktInfo = 5;
    private const int MaxClientBacklog = 1500;     // 单客户端最多积压（含新接入时补发的 GOP 追赶帧）
    private const int MaxUdpPacket = 512;
    private const int MaxGopFrames = 1200;         // GOP 缓存上限（约 20 秒 @60fps，正常 10 秒一个关键帧）
    private const long MaxGopBytes = 16L << 20;    // GOP 缓存字节上限

    private readonly object _sync = new();
    private readonly List<ClientConn> _clients = new();
    private TcpListener? _tcp;
    private UdpClient? _udp;
    private CancellationTokenSource? _cts;
    private Thread? _acceptThread, _udpThread;
    private bool _running;

    // ---- 当前流状态（收包线程写、内部加锁） ----
    private string _codec = "none";       // hevc / avc / av1 / none
    private int _w, _h, _fps;
    private bool _audio;
    private byte[]? _csd;                 // 最近一次看到的参数集（Annex-B）
    private bool _csdDirty;               // 有新的参数集还没发给接收端
    private readonly List<byte[]> _gop = new();   // 当前 GOP：从最近关键帧到现在的成帧包
    private long _gopBytes;

    // ---- 对外状态 ----
    public int TcpPort { get; private set; } = DefaultTcpPort;
    public int UdpPort { get; private set; } = DefaultUdpPort;
    public bool IsRunning => _running;
    public string DisplayName { get; } = Environment.MachineName;
    public int ClientCount { get { lock (_sync) return _clients.Count; } }
    public long BytesSent => Interlocked.Read(ref _bytesOut);
    public long VideoPackets => Interlocked.Read(ref _videoPkts);
    public long AudioPackets => Interlocked.Read(ref _audioPkts);
    /// <summary>当前流信息：视频编码（hevc/avc/none）、宽高。给界面显示用。</summary>
    public string CurrentCodec { get { lock (_sync) return _codec; } }
    public int CurrentWidth { get { lock (_sync) return _w; } }
    public int CurrentHeight { get { lock (_sync) return _h; } }

    private long _bytesOut, _videoPkts, _audioPkts;

    /// <summary>接收端连上/断开时在后台线程触发，界面自行 BeginInvoke。</summary>
    public event Action? ClientsChanged;

    // ================= 生命周期 =================

    public bool Start(int tcpPort = DefaultTcpPort, int udpPort = DefaultUdpPort)
    {
        lock (_sync)
        {
            if (_running) return true;
            TcpPort = tcpPort;
            UdpPort = udpPort;
            _cts = new CancellationTokenSource();
            try
            {
                _tcp = new TcpListener(IPAddress.Any, tcpPort);
                _tcp.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _tcp.Start();
            }
            catch (Exception e)
            {
                Logger.E($"投送转播服务启动失败（TCP {tcpPort} 被占用？）: {e.Message}");
                Stop();
                return false;
            }
            _running = true;
            var ct = _cts.Token;
            _acceptThread = new Thread(() => AcceptLoop(_tcp, ct)) { IsBackground = true, Name = "CastAccept" };
            _acceptThread.Start();

            // 发现端口失败不影响手动填 IP 直连
            try
            {
                _udp = new UdpClient();
                _udp.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                _udp.EnableBroadcast = true;
                _udp.Client.Bind(new IPEndPoint(IPAddress.Any, udpPort));
                _udpThread = new Thread(() => UdpLoop(_udp, ct)) { IsBackground = true, Name = "CastUdp" };
                _udpThread.Start();
            }
            catch (Exception e)
            {
                Logger.W($"投送发现端口 UDP {udpPort} 不可用（接收端可手动填电脑 IP）: {e.Message}");
                try { _udp?.Dispose(); } catch { }
                _udp = null;
            }

            Logger.I($"投送转播服务已启动: TCP {tcpPort} / UDP {udpPort}，电脑名 {DisplayName}，本机地址 {string.Join(", ", LocalIPv4())}");
            return true;
        }
    }

    public void Stop()
    {
        List<ClientConn> toClose;
        lock (_sync)
        {
            if (!_running && _tcp == null && _udp == null) return;
            _running = false;
            try { _cts?.Cancel(); } catch { }
            try { _tcp?.Stop(); } catch { }
            _tcp = null;
            try { _udp?.Close(); } catch { }
            try { _udp?.Dispose(); } catch { }
            _udp = null;
            toClose = new List<ClientConn>(_clients);
            _clients.Clear();
            _csd = null;
            _csdDirty = false;
            _codec = "none";
            _w = _h = 0;
            _gop.Clear();
            _gopBytes = 0;
        }
        foreach (var c in toClose) CloseClient(c);
        try { _acceptThread?.Join(500); } catch { }
        try { _udpThread?.Join(500); } catch { }
        _acceptThread = null;
        _udpThread = null;
        try { _cts?.Dispose(); } catch { }
        _cts = null;
        Logger.I("投送转播服务已停止");
    }

    public void Dispose() => Stop();

    // ================= 来自 LinkSession 的数据 =================

    /// <summary>会话结束/断开：告诉接收端现在没画面了（接收端会显示“等待电脑开始投屏”）。</summary>
    public void ResetStream()
    {
        if (!_running) return;
        bool changed;
        lock (_sync)
        {
            changed = _codec != "none" || _w != 0 || _h != 0;
            _codec = "none";
            _w = _h = 0;
            _csd = null;
            _csdDirty = false;
            _gop.Clear();
            _gopBytes = 0;
            Volatile.Write(ref _streaming, 0);
        }
        if (changed)
        {
            BroadcastFrame(BuildFrame(PktInfo, Encoding.UTF8.GetBytes(BuildInfoJson())));
            Logger.I("转播流已清空（会话结束）");
        }
    }

    /// <summary>
    /// 一个视频包（Annex-B，来自 scrcpy-server 或 SysDVR）。在这里扫参数集/关键帧并转发；
    /// 纯参数集包只用来更新 CSD，不当帧发。
    /// </summary>
    public void OnVideoPacket(byte[] data, int len, bool config, bool key, string codecName, int width, int height, int fps)
    {
        if (!_running || len <= 0) return;
        string codec = MapCodec(codecName);
        if (codec == "none") return;
        if (width > 0 && height > 0) UpdateVideoState(codec, width, height, fps);

        bool hevc = codec == "hevc";
        bool hasVcl, hasKey;
        var paramRanges = new List<(int start, int end)>();   // 每包最多几个参数集，小分配无所谓
        ScanAnnexB(data, len, hevc, paramRanges, out hasVcl, out hasKey);

        if (paramRanges.Count > 0)
        {
            int total = 0;
            foreach (var r in paramRanges) total += r.end - r.start;
            var csd = new byte[total];
            int off = 0;
            foreach (var r in paramRanges)
            {
                Buffer.BlockCopy(data, r.start, csd, off, r.end - r.start);
                off += r.end - r.start;
            }
            lock (_sync)
            {
                if (_csd == null || !_csd.AsSpan().SequenceEqual(csd))
                {
                    _csd = csd;
                    _csdDirty = true;
                }
            }
        }

        // 没有 VCL NAL 的包（scrcpy 的 CSD 包 / SysDVR 纯参数集包）不往接收端发，接收端按 CSD 包处理参数集
        if (!hasVcl) return;

        byte[]? csdToSend = null;
        lock (_sync)
        {
            if (_csdDirty && _csd != null)
            {
                csdToSend = _csd;
                _csdDirty = false;
            }
        }
        if (csdToSend != null) BroadcastFrame(BuildFrame(PktCsd, csdToSend));

        bool isKey = key || hasKey;
        var frame = BuildFrame(isKey ? PktKey : PktDelta, data, len);
        lock (_sync)
        {
            if (isKey)
            {
                _gop.Clear();
                _gop.Add(frame);
                _gopBytes = frame.Length;
            }
            else if (_gop.Count > 0)
            {
                _gop.Add(frame);
                _gopBytes += frame.Length;
                // 太久没关键帧（或码率爆涨）：缓存作废，新接入的接收端等下一个关键帧
                if (_gop.Count > MaxGopFrames || _gopBytes > MaxGopBytes)
                {
                    _gop.Clear();
                    _gopBytes = 0;
                }
            }
        }
        BroadcastFrame(frame);
        Interlocked.Increment(ref _videoPkts);
    }

    /// <summary>解码后的 PCM（s16le 48kHz 立体声）。会在收包线程上调用，必须尽快返回。</summary>
    public void OnPcm16(byte[] data, int len)
    {
        if (!_running || len <= 0) return;
        // 会话没在投屏时（codec=none）不转发音频，避免旧残留
        if (Volatile.Read(ref _streaming) == 0) return;
        if (len > 32768) len = 32768;           // 单包上限，正常 20ms=3840 字节
        BroadcastFrame(BuildFrame(PktPcm, data, len));
        Interlocked.Increment(ref _audioPkts);
    }

    private int _streaming;   // 1 = 当前有会话在投屏

    private void UpdateVideoState(string codec, int w, int h, int fps)
    {
        if (fps <= 0) fps = 60;
        byte[]? info = null;
        lock (_sync)
        {
            if (codec == _codec && w == _w && h == _h && fps == _fps && _streaming == 1) return;
            bool geometryChanged = codec != _codec || w != _w || h != _h;
            _codec = codec;
            _w = w;
            _h = h;
            _fps = fps;
            _audio = true;
            Volatile.Write(ref _streaming, 1);
            if (geometryChanged)
            {
                _csd = null;
                _csdDirty = false;
                _gop.Clear();
                _gopBytes = 0;
            }
            info = Encoding.UTF8.GetBytes(BuildInfoJson());
        }
        BroadcastFrame(BuildFrame(PktInfo, info));
        Logger.I($"转播流状态: {codec} {w}x{h}@{fps}");
    }

    private string BuildInfoJson()
    {
        // 手拼最省事（字段固定、无转义风险：name 用 JSON 序列化单独取）
        string name = JsonSerializer.Serialize(DisplayName);
        return $"{{\"proto\":\"mumucast\",\"v\":1,\"name\":{name},\"codec\":\"{_codec}\",\"w\":{_w},\"h\":{_h},\"fps\":{_fps},\"audio\":{(_audio ? "true" : "false")}}}";
    }

    private static string MapCodec(string? codecName) => (codecName ?? "").Trim().ToLowerInvariant() switch
    {
        "h264" or "avc" or "avc1" => "avc",
        "h265" or "hevc" or "hevc1" => "hevc",
        "av1" or "av01" => "av1",
        _ => "none",
    };

    // ================= Annex-B 扫描 =================

    /// <summary>
    /// 扫 Annex-B 流里的起始码，区分参数集 / VCL / 关键帧。
    /// 参数集：HEVC VPS(32)/SPS(33)/PPS(34)；AVC SPS(7)/PPS(8)。记录 (起始码起点, 下一个起始码或包尾)。
    /// 关键帧：HEVC IDR(19/20)/CRA(21)/BLA(16-18)；AVC IDR(5)。
    /// </summary>
    private static void ScanAnnexB(byte[] buf, int len, bool hevc,
                                   List<(int start, int end)> paramRanges, out bool hasVcl, out bool hasKey)
    {
        hasVcl = false;
        hasKey = false;
        // 第一遍：找所有起始码位置（一包里的 NAL 不会超过几十个，64 足够）
        Span<int> starts = stackalloc int[64];
        int count = 0;
        int i = 0;
        while (i + 3 < len)
        {
            if (buf[i] == 0 && buf[i + 1] == 0)
            {
                if (buf[i + 2] == 1)
                {
                    if (count < starts.Length) starts[count++] = i;
                    i += 3;
                    continue;
                }
                if (buf[i + 2] == 0 && i + 3 < len && buf[i + 3] == 1)
                {
                    if (count < starts.Length) starts[count++] = i;
                    i += 4;
                    continue;
                }
            }
            i++;
        }
        for (int k = 0; k < count; k++)
        {
            int pos = starts[k];
            int scEnd = pos + ((buf[pos + 2] == 1) ? 3 : 4);
            int next = k + 1 < count ? starts[k + 1] : len;
            if (scEnd >= next || scEnd >= len) continue;
            byte hdr = buf[scEnd];
            if (hevc)
            {
                int type = (hdr >> 1) & 0x3F;
                if (type == 32 || type == 33 || type == 34) paramRanges.Add((pos, next));
                else if (type < 32) { hasVcl = true; if (type >= 16 && type <= 21) hasKey = true; }
            }
            else
            {
                int type = hdr & 0x1F;
                if (type == 7 || type == 8) paramRanges.Add((pos, next));
                else if (type >= 1 && type <= 5) { hasVcl = true; if (type == 5) hasKey = true; }
            }
        }
    }

    // ================= 客户端管理 =================

    private static byte[] BuildFrame(byte type, byte[] data, int len = -1)
    {
        if (len < 0) len = data.Length;
        var f = new byte[5 + len];
        f[0] = (byte)(len >> 24); f[1] = (byte)(len >> 16); f[2] = (byte)(len >> 8); f[3] = (byte)len;
        f[4] = type;
        Buffer.BlockCopy(data, 0, f, 5, len);
        return f;
    }

    private void BroadcastFrame(byte[] frame)
    {
        ClientConn[] snapshot;
        lock (_sync)
        {
            if (_clients.Count == 0) return;
            snapshot = _clients.ToArray();
        }
        foreach (var c in snapshot)
        {
            if (c.Enqueue(frame)) Interlocked.Add(ref _bytesOut, frame.Length);
        }
    }

    private void AcceptLoop(TcpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            TcpClient tcp;
            try { tcp = listener.AcceptTcpClient(); }
            catch { break; }
            try
            {
                tcp.NoDelay = true;
                tcp.ReceiveBufferSize = 1 << 20;
                tcp.SendBufferSize = 1 << 20;
                var c = new ClientConn(tcp, (IPEndPoint?)tcp.Client.RemoteEndPoint);
                // 加客户端 + 发首包（流信息、参数集、缓存的 GOP）都在锁内做，保证和直播帧的先后顺序不乱
                int burst;
                lock (_sync)
                {
                    _clients.Add(c);
                    c.Enqueue(BuildFrame(PktInfo, Encoding.UTF8.GetBytes(BuildInfoJson())));
                    if (_csd != null && _csd.Length > 0) c.Enqueue(BuildFrame(PktCsd, _csd));
                    for (int i = 0; i < _gop.Count; i++) c.Enqueue(_gop[i]);
                    burst = _gop.Count;
                }
                Logger.I($"安卓接收端已连接: {c.Remote}（补发 GOP {burst} 帧）");
                var sendThread = new Thread(() => ClientSendLoop(c, ct)) { IsBackground = true, Name = "CastSend" };
                var readThread = new Thread(() => ClientReadLoop(c)) { IsBackground = true, Name = "CastRead" };
                c.SendThread = sendThread;
                sendThread.Start();
                readThread.Start();
                ClientsChanged?.Invoke();
            }
            catch (Exception e)
            {
                Logger.W("接收端接入失败: " + e.Message);
                try { tcp.Close(); } catch { }
            }
        }
    }

    private void ClientSendLoop(ClientConn c, CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && c.Alive)
            {
                if (!c.TryDequeue(400, out var frame)) continue;
                c.Stream.Write(frame, 0, frame.Length);
            }
        }
        catch { /* 对端断开 */ }
        finally { RemoveClient(c); }
    }

    private void ClientReadLoop(ClientConn c)
    {
        // 接收端目前不需要回传任何指令；这里只为感知对端断开（读到 0/异常就收尾）
        try
        {
            var buf = new byte[128];
            while (c.Alive)
            {
                int n = c.Stream.Read(buf, 0, buf.Length);
                if (n <= 0) break;
            }
        }
        catch { }
        finally { CloseClient(c); }
    }

    private void CloseClient(ClientConn c)
    {
        if (!c.Alive) { RemoveClient(c); return; }
        c.Alive = false;
        try { c.Tcp.Close(); } catch { }
        c.Wake();
        RemoveClient(c);
    }

    private void RemoveClient(ClientConn c)
    {
        bool removed;
        lock (_sync) { removed = _clients.Remove(c); }
        if (!removed) return;
        c.Alive = false;
        try { c.Tcp.Close(); } catch { }
        Logger.I($"安卓接收端已断开: {c.Remote}（剩 {ClientCount} 台）");
        try { ClientsChanged?.Invoke(); } catch { }
    }

    private void UdpLoop(UdpClient udp, CancellationToken ct)
    {
        var remote = new IPEndPoint(IPAddress.Any, 0);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var data = udp.Receive(ref remote);
                if (data.Length == 0 || data.Length > MaxUdpPacket) continue;
                string req = Encoding.ASCII.GetString(data).Trim();
                if (req != DiscoverRequest) continue;
                string name = Convert.ToBase64String(Encoding.UTF8.GetBytes(DisplayName));
                var reply = Encoding.ASCII.GetBytes($"{DiscoverReplyPrefix} {TcpPort} {name}");
                udp.Send(reply, reply.Length, remote);
            }
            catch { if (ct.IsCancellationRequested) break; }
        }
    }

    // ================= 工具 =================

    /// <summary>本机所有 IPv4 局域网地址（给界面显示“在接收端填这个地址”）。</summary>
    public static List<string> LocalIPv4()
    {
        var list = new List<string>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    list.Add(ua.Address.ToString());
                }
            }
        }
        catch { }
        return list;
    }

    private sealed class ClientConn
    {
        public readonly TcpClient Tcp;
        public readonly NetworkStream Stream;
        public readonly string Remote;
        public Thread? SendThread;
        public volatile bool Alive = true;

        private readonly ConcurrentQueue<byte[]> _queue = new();
        private readonly SemaphoreSlim _signal = new(0);
        private int _queued;

        public ClientConn(TcpClient tcp, IPEndPoint? remote)
        {
            Tcp = tcp;
            Stream = tcp.GetStream();
            Remote = remote?.ToString() ?? "?";
        }

        /// <summary>入队一帧（整帧共享同一 byte[]，各客户端只读）。返回 false 表示客户端已死。</summary>
        public bool Enqueue(byte[] frame)
        {
            if (!Alive) return false;
            _queue.Enqueue(frame);
            int n = Interlocked.Increment(ref _queued);
            // 积压超限（接收端卡顿/网络很差）：丢最旧的，宁可让接收端画面跳一下也不要越积越延迟
            while (n > MaxClientBacklog && _queue.TryDequeue(out _))
                n = Interlocked.Decrement(ref _queued);
            try { _signal.Release(); } catch (SemaphoreFullException) { }
            return true;
        }

        public bool TryDequeue(int timeoutMs, out byte[] frame)
        {
            if (!_signal.Wait(timeoutMs)) { frame = Array.Empty<byte>(); return false; }
            if (_queue.TryDequeue(out frame!)) { Interlocked.Decrement(ref _queued); return true; }
            frame = Array.Empty<byte>();
            return false;
        }

        public void Wake() { try { _signal.Release(); } catch { } }
    }
}
