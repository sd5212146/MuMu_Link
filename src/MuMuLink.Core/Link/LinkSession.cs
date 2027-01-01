using System.Diagnostics;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Cast;
using MuMuLink.Core.Input;
using MuMuLink.Core.Media;
using MuMuLink.Core.Render;
using MuMuLink.Core.Scrcpy;
using MuMuLink.Core.Switch;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Link;

/// <summary>运行指标。全部为无锁写入 + 定时读取，避免拖慢媒体线程。</summary>
public sealed class LinkStats
{
    private long _frames;
    private long _decoded;
    private long _bytes;
    private long _lastFrames;
    private long _lastBytes;
    private long _lastSampleTs = Stopwatch.GetTimestamp();
    private double _pipelineEwma;
    private double _pipelineMax;
    private double _decodeEwma;      // 收到包 → 解码完成（含子进程管道往返）
    private double _renderEwma;      // 解码完成 → Present 返回
    private double _decodeMax;
    private double _renderMax;
    private double _e2eEwma = -1;
    private double _frameGapMs;
    private long _lastFrameTs;
    private long _dropped;

    public double Fps { get; private set; }
    public double DecodeFps { get; private set; }
    public double BitrateMbps { get; private set; }
    private long _lastDecoded;
    public long TotalFrames => Interlocked.Read(ref _frames);
    public long DroppedPackets => Interlocked.Read(ref _dropped);

    public void OnPacketReceived(int size) => Interlocked.Add(ref _bytes, size);
    public void OnDropped() => Interlocked.Add(ref _dropped, 1);
    public void OnFrameDecoded() => Interlocked.Increment(ref _decoded);

    /// <summary>解码完成、准备呈现时调用。</summary>
    public void OnFramePresented(in RawFrame f, double presentDoneMs)
    {
        Interlocked.Increment(ref _frames);
        long now = Stopwatch.GetTimestamp();

        if (_lastFrameTs != 0)
        {
            double gap = (now - _lastFrameTs) * 1000.0 / Stopwatch.Frequency;
            _frameGapMs = _frameGapMs == 0 ? gap : _frameGapMs * 0.8 + gap * 0.2;
        }
        _lastFrameTs = now;

        double pipeline = (now - f.RecvTimestamp) * 1000.0 / Stopwatch.Frequency;
        _pipelineEwma = _pipelineEwma == 0 ? pipeline : _pipelineEwma * 0.85 + pipeline * 0.15;
        if (pipeline > _pipelineMax) _pipelineMax = pipeline;

        // 分段：定位延迟到底卡在解码端还是上屏端（指针只在回调期间有效，这里先把时间戳算完）
        if (f.DecodeDoneTimestamp > f.RecvTimestamp)
        {
            double dec = (f.DecodeDoneTimestamp - f.RecvTimestamp) * 1000.0 / Stopwatch.Frequency;
            _decodeEwma = _decodeEwma == 0 ? dec : _decodeEwma * 0.85 + dec * 0.15;
            if (dec > _decodeMax) _decodeMax = dec;
            double ren = (now - f.DecodeDoneTimestamp) * 1000.0 / Stopwatch.Frequency;
            _renderEwma = _renderEwma == 0 ? ren : _renderEwma * 0.85 + ren * 0.15;
            if (ren > _renderMax) _renderMax = ren;
        }
    }

    /// <summary>由 UI 定时器调用，刷新窗口统计。</summary>
    public void Sample()
    {
        long now = Stopwatch.GetTimestamp();
        double dt = (now - _lastSampleTs) / (double)Stopwatch.Frequency;
        if (dt <= 0.2) return;

        long frames = Interlocked.Read(ref _frames);
        long decoded = Interlocked.Read(ref _decoded);
        long bytes = Interlocked.Read(ref _bytes);
        Fps = (frames - _lastFrames) / dt;
        DecodeFps = (decoded - _lastDecoded) / dt;
        _lastDecoded = decoded;
        BitrateMbps = (bytes - _lastBytes) * 8.0 / 1e6 / dt;
        _lastFrames = frames;
        _lastBytes = bytes;
        _lastSampleTs = now;
    }

    /// <summary>从收到帧到画到屏幕的本地耗时（不含设备端采集+编码）。</summary>
    public double PipelineMs => _pipelineEwma;
    public double PipelineMaxMs => _pipelineMax;
    /// <summary>收到包 → 解码完成（瓶颈大概率在这一段：子进程管道 + 解码器内部缓冲）。</summary>
    public double DecodeMs => _decodeEwma;
    public double DecodeMaxMs => _decodeMax;
    /// <summary>解码完成 → Present 返回（渲染队列等待 + 上传 + 回压）。</summary>
    public double RenderMs => _renderEwma;
    public double RenderMaxMs => _renderMax;
    public double FrameGapMs => _frameGapMs;

    /// <summary>端到端估计（需要设备时钟偏移标定，未标定时为 -1）。</summary>
    public double EstimatedLatencyMs => _e2eEwma;

    internal void SetE2E(double ms) => _e2eEwma = _e2eEwma < 0 ? ms : _e2eEwma * 0.85 + ms * 0.15;

    public void Reset()
    {
        _frames = _bytes = _lastFrames = _lastBytes = 0;
        _pipelineEwma = 0;
        _pipelineMax = 0;
        _decodeEwma = _renderEwma = 0;
        _decodeMax = _renderMax = 0;
        _frameGapMs = 0;
        _lastFrameTs = 0;
        _dropped = 0;
        _e2eEwma = -1;
        _lastSampleTs = Stopwatch.GetTimestamp();
    }
}

/// <summary>
/// 一次完整投屏会话：adb + 设备端服务 + 解码 + 渲染 + 输入。
/// </summary>
public sealed class LinkSession : IDisposable
{
    private readonly AdbManager _adb;
    private readonly byte[] _ctlBuf = new byte[4096];
    private readonly object _ctlSync = new();

    private IVideoDecoder? _decoder;
    private D3D11Renderer? _renderer;
    private RenderPump? _pump;
    private GamepadPoller? _gamepad;
    private UhidGamepad? _uhidGamepad;
    private bool _gamepadCreated;
    // 虚拟手柄合并状态：PC 手柄（轮询线程）+ 键盘映射（UI 线程）共用一个虚拟设备
    private readonly object _gpLock = new();
    private bool _pcGamepadOn;
    private bool _keyGamepadOn;
    private GamepadState _pcState;
    private GamepadState _lastSentState;
    private bool _hasSentState;
    private string _padLayout = KeyGamepadMap.LayoutXbox;
    private readonly Dictionary<int, string> _keyMap = new();   // Windows 虚拟键码 -> 逻辑键名
    private readonly HashSet<string> _keyHeld = new();           // 当前按下的逻辑键名
    private long _deviceClockOffsetMs;   // 设备时钟 -> 本机 Stopwatch 的偏移
    private bool _clockSynced;
    private int _renderW, _renderH;
    private bool _needKeyframe = true;
    private int _skippedUntilKey;
    // 补帧设置：先记下来，连上（渲染器建好）时应用；连接中改则立即透传
    private bool _lsfgEnabled;
    private string? _lsfgDllPath;
    private string _lsfgMode = "lossless";
    private int _lsfgFrames = 1;
    private int _lsfgTargetFps;
    private int _lsfgFlowScale = 2;
    private bool _lsfgPerf;
    // 超分辨率（FSR）开关：同补帧，先记住，渲染器建好时应用
    private bool _upscaleEnabled = false;
    private float _fsrSharpness = 0.2f;

    public ScrcpyClient Client { get; }
    public LinkStats Stats { get; } = new();
    public AudioPipeline Audio { get; } = new();
    /// <summary>投送转播（PC → 安卓电视/便携屏）：由 MainForm 创建并挂上，转播开关由服务自身 Start/Stop 控制。</summary>
    public CastRelay? Cast { get; set; }
    public LinkOptions Options { get; private set; } = new();
    public IntPtr RenderTarget { get; private set; }

    // ---- Switch（SysDVR）会话 ----
    private SysDvrClient? _sysdvr;
    private bool _switchMode;
    private int _acceptPackets = 1;

    /// <summary>当前会话是不是 Switch（SysDVR 网络模式）。</summary>
    public bool IsSwitchMode => _switchMode;
    public bool IsConnected => _switchMode ? _sysdvr?.IsRunning == true : Client.IsRunning;
    public RenderPump? Pump => _pump;
    /// <summary>当前解码后端名（ffmpeg-pipe / mf-gpu / mf-sysmem），未连接时为空。</summary>
    public string DecoderName => _decoder?.BackendName ?? "";

    // ---- 对安卓 / Switch 两种来源统一暴露的访问器 ----
    public string DeviceName => _switchMode ? (_sysdvr?.DeviceName ?? "") : Client.DeviceName;
    public string Serial => _switchMode ? (_sysdvr?.Serial ?? "") : Client.Serial;
    public int FrameWidth => _switchMode ? (_sysdvr?.FrameWidth ?? 0) : Client.FrameWidth;
    public int FrameHeight => _switchMode ? (_sysdvr?.FrameHeight ?? 0) : Client.FrameHeight;
    public string ActiveVideoCodecName => _switchMode ? (_sysdvr?.ActiveVideoCodecName ?? "") : Client.ActiveVideoCodecName;

    public event Action? Connected;
    public event Action<string?>? Disconnected;
    public event Action? FrameArrived;
    public event Action<int, int>? SessionResized;

    /// <summary>auto | avcodec | ffmpeg | mf（auto = 进程内 avcodec，不可用时自动回落 ffmpeg）。</summary>
    public string DecoderBackend { get; set; } = "auto";

    public LinkSession(AdbManager adb, string? serverJarPath = null)
    {
        _adb = adb;
        Client = new ScrcpyClient(adb, serverJarPath);
        Client.VideoPacket += OnVideoPacket;
        Client.AudioPacket += OnAudioPacket;
        Client.SessionResized += OnSessionResized;
        Client.Stopped += r => Disconnected?.Invoke(r);
        // 音频解码后的 PCM 旁路给转播服务（不占额外开销，开关在 CastRelay 内部）
        Audio.CastTap += (data, len) => Cast?.OnPcm16(data, len);
    }

    public async Task StartAsync(string serial, LinkOptions options, IntPtr hwnd,
                                 IProgress<string>? progress = null, CancellationToken ct = default)
    {
        Options = options;
        RenderTarget = hwnd;
        _switchMode = false;
        Volatile.Write(ref _acceptPackets, 1);

        // 新会话是新的设备端服务，之前的虚拟手柄已不存在，需要重新创建
        lock (_gpLock)
        {
            _gamepadCreated = false;
            _hasSentState = false;
            _keyHeld.Clear();
            _pcState = default;
        }

        // 先连好设备端服务，再建 D3D 交换链：连接期间的黑色/文字提示全由 GDI 画，
        // 不让交换链和提示层抢同一个 HWND（之前两边轮流上屏，整个等待页面会闪）。
        await Client.StartAsync(serial, options, progress, ct).ConfigureAwait(false);
        if (ct.IsCancellationRequested || !Client.IsRunning) return;

        // 交换链必须按窗口当前真实尺寸建立：用固定小尺寸建、之后再不 Resize 的话，
        // DXGI 会把小块后台缓冲拉伸填满窗口，画面既变形又显示不全。
        var (cw, ch) = ClientSizeOf(hwnd);
        _renderer = new D3D11Renderer(hwnd, cw, ch);
        ApplyLsfgToRenderer(_renderer);
        _renderer.UpscaleEnabled = _upscaleEnabled;
        _renderer.FsrSharpness = _fsrSharpness;
        _pump = new RenderPump(_renderer, hwnd) { OnPresented = OnPresented };
        if (_renderW > 0 && _renderH > 0) _pump.Resize(_renderW, _renderH);

        _ = Task.Run(() => SyncDeviceClockAsync(serial, ct), ct);
        Connected?.Invoke();
    }

    /// <summary>
    /// 连接 Nintendo Switch（SysDVR 网络/TCP Bridge 模式）。视频 9911 / 音频 9922，
    /// 画面固定 1280×720 H.264，音频为 16bit PCM 48kHz 立体声。
    /// </summary>
    public async Task StartSwitchAsync(string host, LinkOptions options, IntPtr hwnd,
                                       IProgress<string>? progress = null, CancellationToken ct = default,
                                       string? serial = null, string? version = null)
    {
        Stop();
        Options = options;
        RenderTarget = hwnd;
        _switchMode = true;
        Volatile.Write(ref _acceptPackets, 1);
        _needKeyframe = true;
        _clockSynced = false;

        var dvr = new SysDvrClient();
        dvr.VideoPacket += OnVideoPacket;
        dvr.AudioPacket += OnPcmPacket;
        dvr.Disconnected += r =>
        {
            if (ReferenceEquals(_sysdvr, dvr)) Disconnected?.Invoke(r);
        };
        _sysdvr = dvr;

        await dvr.StartAsync(host, options.AudioEnabled, progress, ct, serial, version).ConfigureAwait(false);
        if (ct.IsCancellationRequested || !dvr.IsRunning) return;

        progress?.Report("正在打开画面…");
        var (cw, ch) = ClientSizeOf(hwnd);
        _renderer = new D3D11Renderer(hwnd, cw, ch);
        ApplyLsfgToRenderer(_renderer);
        _renderer.UpscaleEnabled = _upscaleEnabled;
        _renderer.FsrSharpness = _fsrSharpness;
        _pump = new RenderPump(_renderer, hwnd) { OnPresented = OnPresented };
        if (_renderW > 0 && _renderH > 0) _pump.Resize(_renderW, _renderH);

        SessionResized?.Invoke(dvr.FrameWidth, dvr.FrameHeight);
        Connected?.Invoke();
    }

    /// <summary>
    /// 粗略标定设备与本机时钟：取多次 adb 往返中的最小值，偏差约 ±RTT/2。
    /// 只用于 HUD 的"端到端估计"，不作为精确结论。
    /// </summary>
    private async Task SyncDeviceClockAsync(string serial, CancellationToken ct)
    {
        try
        {
            int best = int.MaxValue;
            long bestUptimeUs = 0, bestLocalTs = 0;
            for (int i = 0; i < 5 && !ct.IsCancellationRequested; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                var r = await Task.Run(() => _adb.Shell(serial, "cat /proc/uptime", 4000), ct).ConfigureAwait(false);
                long t1 = Stopwatch.GetTimestamp();
                int rttMs = (int)(ScrcpyClient.TimestampToMs(t0, t1));
                var first = r.StdOut.Split(' ')[0];
                if (double.TryParse(first, System.Globalization.NumberStyles.Float,
                        System.Globalization.CultureInfo.InvariantCulture, out double uptimeSec))
                {
                    if (rttMs < best)
                    {
                        best = rttMs;
                        bestUptimeUs = (long)(uptimeSec * 1_000_000);
                        bestLocalTs = t0 + (t1 - t0) / 2;
                    }
                }
            }
            if (bestLocalTs != 0)
            {
                // 设备 PTS 用的时间基准与 /proc/uptime 不完全一致，这里只做量级参考
                _deviceClockOffsetMs = bestLocalTs / TimeSpan.TicksPerMillisecond * 1 - bestUptimeUs / 1000;
                _clockSynced = true;
                Logger.D($"时钟标定 RTT={best}ms");
            }
        }
        catch (Exception e) { Logger.D("时钟标定失败（不影响投屏）: " + e.Message); }
    }

    private void OnSessionResized(int w, int h)
    {
        var d = _decoder;
        if (d == null) return;
        // 尺寸/方向切换时，旧解码器还在按老尺寸切帧，直接复用会错位卡死；
        // 最稳的做法是丢掉当前解码器，等下一个关键帧重建。
        Logger.I($"会话尺寸变化 {w}x{h}，重建解码器");
        _decoder = null;
        _needKeyframe = true;   // 新解码器等下一个 CSD/关键帧再开工，避免花屏
        try { d.FrameReady -= OnDecodedFrame; d.Dispose(); } catch { }
        SessionResized?.Invoke(w, h);
    }

    private int _audioStarted;

    private void OnAudioPacket(byte[] data, int len, long ptsUs, bool config, long recvTs)
    {
        // 首包到达时再拉起解码/播放，避免设备端不支持音频时白占一个输出设备
        if (Interlocked.CompareExchange(ref _audioStarted, 1, 0) == 0)
            Audio.Start(48000, 2);
        Audio.OnPacket(data, len, config, ptsUs);
    }

    /// <summary>SysDVR 音频：16bit PCM 48kHz 立体声。</summary>
    private void OnPcmPacket(byte[] data, int len, long ptsUs, long recvTs)
    {
        if (Volatile.Read(ref _acceptPackets) == 0) return;
        if (Interlocked.CompareExchange(ref _audioStarted, 1, 0) == 0)
            Audio.Start(SysDvrClient.AudioSampleRate, SysDvrClient.AudioChannels);
        Audio.OnPcm16(data, len, ptsUs);
    }

    private void OnVideoPacket(byte[] data, int len, long ptsUs, bool config, bool key, long recvTs)
    {
        if (Volatile.Read(ref _acceptPackets) == 0) return;
        Stats.OnPacketReceived(len);

        // 投送转播：原样转发原始包（不解码不重编），接收端自己用 MediaCodec 解
        Cast?.OnVideoPacket(data, len, config, key, ActiveVideoCodecName, FrameWidth, FrameHeight, Options.MaxFps);

        var d = _decoder;
        if (d == null)
        {
            if (FrameWidth <= 0 || FrameHeight <= 0) return;

            // 关键：刚建（或方向切换后重建）的解码器必须从 CSD 或关键帧开始喂。
            // 否则它会拿一个没有参考帧的中间 P 帧去解，屏幕会花好一阵直到下一个 IDR。
            if (_needKeyframe && !config && !key)
            {
                Stats.OnDropped();
                _skippedUntilKey++;
                return;
            }

            d = CreateDecoder(ActiveVideoCodecName, FrameWidth, FrameHeight);
            if (Volatile.Read(ref _acceptPackets) == 0)
            {
                try { d.Dispose(); } catch { }
                return;
            }
            _decoder = d;
            d.FrameReady += OnDecodedFrame;
            d.PacketDropped += Stats.OnDropped;
            Logger.I($"解码器从 {(config ? "CSD" : "关键帧")} 起步（之前跳过 {_skippedUntilKey} 包非关键数据）");
            _skippedUntilKey = 0;
            _needKeyframe = false;
        }

        d.Decode(data.AsSpan(0, len), ptsUs, config, key, recvTs);
    }

    private IVideoDecoder CreateDecoder(string codecName, int w, int h)
    {
        string backend = (DecoderBackend ?? "auto").Trim().ToLowerInvariant();
        // auto = 进程内 avcodec（直接 P/Invoke scrcpy 随包的 avcodec-63.dll，无子进程管道，
        // 每包同步解出，延迟 1~2ms）。找不到库或解不了时自动回落 ffmpeg 子进程。
        // 本机 Intel 驱动没注册 HEVC 硬解 MFT，要用 MF 必须显式 --decoder=mf。
        if (backend is "" or "auto") backend = "avcodec";

        if (backend is "avcodec" or "inproc")
        {
            try
            {
                var dec = new AvCodecDecoder(codecName, w, h);
                Logger.I($"解码后端: 进程内 avcodec ({dec.CodecImpl})");
                return dec;
            }
            catch (Exception e)
            {
                Logger.W("进程内 avcodec 不可用，回落 ffmpeg: " + e.Message);
            }
        }

        if (backend == "mf")
        {
            try
            {
                var mf = new MediaFoundationDecoder(codecName, w, h);
                Logger.I("解码后端: MediaFoundation 硬件解码");
                return mf;
            }
            catch (Exception e)
            {
                Logger.W("MediaFoundation 解码器不可用，回落 ffmpeg: " + e.Message);
            }
        }

        var ff = AppPaths.ResolveFfmpeg() ?? throw new FileNotFoundException("找不到 ffmpeg.exe");
        // 实验开关：MUMULINK_FF_ARGS 可以直接往 ffmpeg 输入端加参数，不用重编（查延迟时用）
        string extra = Environment.GetEnvironmentVariable("MUMULINK_FF_ARGS") ?? "";
        Logger.I("解码后端: ffmpeg 子进程" + (extra.Length > 0 ? " (额外参数: " + extra + ")" : ""));
        return new FfmpegPipeDecoder(ff, codecName, w, h, 0, null, extra.Length > 0 ? extra : null);
    }

    private void OnDecodedFrame(RawFrame frame)
    {
        var p = _pump;
        if (p == null) return;
        // 解码线程只交帧，不 Present；这样上屏端的回压不会反向卡死解码
        Stats.OnFrameDecoded();
        p.Submit(frame);
    }

    // ---------------- 输入 ----------------

    public void NotifyRenderSize(int w, int h)
    {
        if (w <= 0 || h <= 0) return;
        _renderW = w;
        _renderH = h;
        _pump?.Resize(w, h);   // 未连接时先记下来，连上后补一次
    }

    private static (int w, int h) ClientSizeOf(IntPtr hwnd)
    {
        try
        {
            if (Win32Native.GetClientRect(hwnd, out var r) && r.Right > 1 && r.Bottom > 1)
                return (r.Right, r.Bottom);
        }
        catch { }
        return (1280, 720);
    }

    public void SetTearing(bool allow) => _renderer?.SetTearing(allow);

    /// <summary>补帧在渲染器里是否真的在跑（给界面显示状态用）。</summary>
    public bool LsfgActive => _renderer?.LsfgActive ?? false;
    /// <summary>补帧没起来的原因；正常为 null。</summary>
    public string? LsfgError => _renderer?.LsfgError;

    /// <summary>补帧命令提交的 CPU 耗时（毫秒，EWMA）。</summary>
    public double LsfgGenMs => _renderer?.LsfgGenMs ?? 0;
    /// <summary>真帧被中间帧 pacing 压住的时长（毫秒，EWMA）≈ 补帧新增延迟。</summary>
    public double LsfgHoldMs => _renderer?.LsfgHoldMs ?? 0;
    /// <summary>最近一个源帧实际补了几张中间帧。</summary>
    public int LsfgLastN => _renderer?.LsfgLastN ?? 0;
    /// <summary>屏幕刷新周期（毫秒），0 = 未知。</summary>
    public double RefreshMs => _renderer?.RefreshMs ?? 0;

    /// <summary>补帧设置（在 PC 的 D3D11 上生成中间帧）：连接中改立即生效，未连接则连上时应用。
    /// targetFps=0 表示无上限（按倍率），60/90/120 表示补到这个帧率就不再往上补。
    /// flowScale 只对内置方案有效：4=标准光流，2=精细光流（消马赛克，更吃显卡）。</summary>
    public void SetLsfg(bool enabled, string? dllPath, int generatedFrames = 1, int targetFps = 0, string mode = "lossless", int flowScale = 2)
    {
        _lsfgEnabled = enabled;
        _lsfgDllPath = dllPath;
        _lsfgMode = mode is "builtin" or "blend" ? mode : "lossless";
        _lsfgFrames = Math.Clamp(generatedFrames, 1, 3);
        _lsfgTargetFps = targetFps;
        _lsfgFlowScale = flowScale == 2 ? 2 : 4;
        var r = _renderer;
        if (r != null) ApplyLsfgToRenderer(r);
    }

    private void ApplyLsfgToRenderer(D3D11Renderer r)
    {
        r.LsfgGeneratedFrames = _lsfgFrames;
        r.LsfgTargetFps = _lsfgTargetFps;
        r.LsfgMode = _lsfgMode;
        r.LsfgFlowScale = _lsfgFlowScale;
        r.LsfgPerformance = _lsfgPerf;
        r.LsfgDllPath = _lsfgDllPath;
        r.LsfgEnabled = _lsfgEnabled && (_lsfgMode != "lossless" || !string.IsNullOrEmpty(_lsfgDllPath));
    }

    /// <summary>小黄鸭补帧的 performance 档（仅对 Lossless 方案有效）：连接中改立即重建管线。</summary>
    public void SetLsfgPerformance(bool performance)
    {
        _lsfgPerf = performance;
        var r = _renderer;
        if (r != null) r.LsfgPerformance = performance;
    }

    public bool RendererSettings(bool vsync, int scaleMode, int colorMode, float brightness, float contrast, float saturation)
    {
        var r = _renderer;
        if (r == null) return false;
        r.VSync = vsync;
        r.ScaleMode = scaleMode;
        r.ColorMode = colorMode;
        r.Brightness = brightness;
        r.Contrast = contrast;
        r.Saturation = saturation;
        return true;
    }

    /// <summary>锐化强度 0..1，单独走一个口，免得把 RendererSettings 的参数列撑长。</summary>
    public void SetSharpen(float sharpen)
    {
        var r = _renderer;
        if (r != null) r.Sharpen = Math.Clamp(sharpen, 0f, 1f);
    }

    /// <summary>超分辨率（FSR 1.0）开关：连接中改立即生效，未连接则连上时应用。</summary>
    public void SetUpscale(bool enabled)
    {
        _upscaleEnabled = enabled;
        var r = _renderer;
        if (r != null) r.UpscaleEnabled = enabled;
    }

    /// <summary>超分辨率（FSR）锐化强度 0..1（映射 RCAS stops = 2×值），独立于普通“清晰度”锐化。</summary>
    public void SetFsrSharpness(float sharpness)
    {
        _fsrSharpness = Math.Clamp(sharpness, 0f, 1f);
        var r = _renderer;
        if (r != null) r.FsrSharpness = _fsrSharpness;
    }

    /// <summary>超分辨率开关是否生效（给界面显示状态用）。</summary>
    public bool UpscaleActive => _renderer?.UpscaleActive ?? false;

    /// <summary>把窗口坐标换算成视频像素坐标；不在画面内返回 false。</summary>
    public bool MapClientPoint(int px, int py, int clientW, int clientH, out int vx, out int vy)
    {
        vx = vy = 0;
        int w = FrameWidth, h = FrameHeight;
        if (w <= 0 || h <= 0 || clientW <= 0 || clientH <= 0) return false;

        float srcAspect = w / (float)h;
        float outAspect = clientW / (float)clientH;
        float vw, vh;
        if (srcAspect > outAspect) { vw = clientW; vh = clientW / srcAspect; }
        else { vh = clientH; vw = clientH * srcAspect; }
        float ox = (clientW - vw) / 2f, oy = (clientH - vh) / 2f;

        if (px < ox || py < oy || px > ox + vw || py > oy + vh) return false;
        vx = (int)Math.Clamp((px - ox) / vw * w, 0, w - 1);
        vy = (int)Math.Clamp((py - oy) / vh * h, 0, h - 1);
        return true;
    }

    public void SendTouch(byte action, ulong pointerId, int vx, int vy, float pressure, int buttons)
    {
        if (!Client.IsRunning || !Options.ControlEnabled) return;
        lock (_ctlSync)
        {
            var msg = ControlMsg.Touch(_ctlBuf, action, pointerId, vx, vy,
                Client.FrameWidth, Client.FrameHeight, pressure, 0, buttons);
            Client.SendControl(msg);
        }
    }

    public void SendScroll(int vx, int vy, float h, float v, int buttons)
    {
        if (!Client.IsRunning || !Options.ControlEnabled) return;
        lock (_ctlSync)
        {
            var msg = ControlMsg.Scroll(_ctlBuf, vx, vy, Client.FrameWidth, Client.FrameHeight, h, v, buttons);
            Client.SendControl(msg);
        }
    }

    public void SendKey(byte action, int keycode, int meta = 0)
    {
        if (!Client.IsRunning || !Options.ControlEnabled) return;
        lock (_ctlSync)
        {
            var msg = ControlMsg.Key(_ctlBuf, action, keycode, 0, meta);
            Client.SendControl(msg);
        }
    }

    public void SendSimple(byte type)
    {
        if (!Client.IsRunning || !Options.ControlEnabled) return;
        lock (_ctlSync) { Client.SendControl(ControlMsg.Simple(_ctlBuf, type)); }
    }

    public void SetScreenPower(bool on)
    {
        if (!Client.IsRunning || !Options.ControlEnabled) return;
        lock (_ctlSync) { Client.SendControl(ControlMsg.SetDisplayPower(_ctlBuf, on)); }
    }

    /// <summary>启用/停用 PC 手柄 -> 安卓虚拟手柄（与键盘当手柄合并到同一个虚拟设备）。</summary>
    public void EnableGamepad(bool enable, int userIndex = 0)
    {
        if (_switchMode) return;
        lock (_gpLock)
        {
            if (enable)
            {
                if (_gamepad == null)
                {
                    _uhidGamepad ??= new UhidGamepad(3);
                    _gamepad = new GamepadPoller(userIndex);
                    _gamepad.StateChanged += OnGamepadState;
                    Logger.I("已开启 PC 手柄直通（虚拟 Xbox360 手柄）");
                }
                _pcGamepadOn = true;
            }
            else
            {
                if (_gamepad != null)
                {
                    _gamepad.StateChanged -= OnGamepadState;
                    _gamepad.Dispose();
                    _gamepad = null;
                }
                _pcGamepadOn = false;
                _pcState = default;
            }
            EnsureAndSendLocked(force: true);
        }
    }

    /// <summary>
    /// 键盘当手柄：开关、布局（xbox / switch）和键位表（逻辑键名 -> Windows 虚拟键码）。
    /// 与 PC 手柄共用同一个 UHID 虚拟手柄，状态按位合并。
    /// </summary>
    public void SetKeyGamepad(bool enable, string layout, IReadOnlyDictionary<string, int>? map)
    {
        if (_switchMode) { _keyGamepadOn = false; return; }
        lock (_gpLock)
        {
            _keyGamepadOn = enable;
            _padLayout = string.Equals(layout, KeyGamepadMap.LayoutSwitch, StringComparison.OrdinalIgnoreCase)
                ? KeyGamepadMap.LayoutSwitch : KeyGamepadMap.LayoutXbox;
            _keyMap.Clear();
            if (map != null)
                foreach (var kv in map) _keyMap[kv.Value] = kv.Key;
            if (!enable) _keyHeld.Clear();
            if (enable && _uhidGamepad == null) _uhidGamepad = new UhidGamepad(3);
            EnsureAndSendLocked(force: true);
        }
    }

    /// <summary>
    /// 键盘当手柄：按下/抬起一个键。已开启且该键绑定了手柄键时返回 true
    /// （调用方不要再把它当安卓按键发）；否则返回 false 走原来的键盘映射。
    /// </summary>
    public bool HandleKeyGamepad(int vk, bool down)
    {
        if (_switchMode) return false;
        lock (_gpLock)
        {
            if (!_keyGamepadOn) return false;
            if (!_keyMap.TryGetValue(vk, out var name)) return false;
            bool changed = down ? _keyHeld.Add(name) : _keyHeld.Remove(name);
            if (changed) EnsureAndSendLocked(force: false);
            return true;
        }
    }

    /// <summary>松开所有键盘手柄键（窗口失焦、弹窗时调用），避免卡键。</summary>
    public void ReleaseGamepadKeys()
    {
        lock (_gpLock)
        {
            if (_keyHeld.Count == 0) return;
            _keyHeld.Clear();
            EnsureAndSendLocked(force: false);
        }
    }

    private void OnGamepadState(GamepadState st)
    {
        lock (_gpLock)
        {
            if (!_pcGamepadOn) return;
            _pcState = st;
            EnsureAndSendLocked(force: false);
        }
    }

    /// <summary>没有可用的手柄来源就销毁虚拟手柄；有来源就确保已创建并按需发一帧状态。</summary>
    private void EnsureAndSendLocked(bool force)
    {
        var gp = _uhidGamepad;
        if (gp == null || !Client.IsRunning) return;

        if (!_pcGamepadOn && !_keyGamepadOn)
        {
            if (_gamepadCreated)
            {
                Span<byte> d = stackalloc byte[8];
                gp.BuildDestroy(d);
                Client.SendControl(d[..3]);
                _gamepadCreated = false;
                _hasSentState = false;
            }
            return;
        }

        // UhidCreate 报文 = 头 + 设备名 + 79 字节报告描述符，约 110 字节，别再用 64 装不下
        Span<byte> buf = stackalloc byte[256];
        int len;
        if (!_gamepadCreated)
        {
            gp.BuildCreate(buf, out len);
            Client.SendControl(buf[..len]);
            _gamepadCreated = true;
            _hasSentState = false;
            force = true;
        }

        var st = BuildMergedStateLocked();
        if (!force && _hasSentState && st.SameAs(_lastSentState)) return;
        gp.BuildReport(buf, st, out len);
        Client.SendControl(buf[..len]);
        _lastSentState = st;
        _hasSentState = true;
    }

    /// <summary>把 PC 手柄状态和键盘映射按键合并成一份虚拟手柄状态。</summary>
    private GamepadState BuildMergedStateLocked()
    {
        var st = _pcGamepadOn ? _pcState : default;
        if (!_keyGamepadOn || _keyHeld.Count == 0) return st;

        bool sw = _padLayout == KeyGamepadMap.LayoutSwitch;
        ushort bitA = sw ? UhidGamepad.East : UhidGamepad.South;
        ushort bitB = sw ? UhidGamepad.South : UhidGamepad.East;
        ushort bitX = sw ? UhidGamepad.North : UhidGamepad.West;
        ushort bitY = sw ? UhidGamepad.West : UhidGamepad.North;

        ushort bits = 0;
        bool up = false, down = false, left = false, right = false;
        foreach (var name in _keyHeld)
        {
            switch (name)
            {
                case "A": bits |= bitA; break;
                case "B": bits |= bitB; break;
                case "X": bits |= bitX; break;
                case "Y": bits |= bitY; break;
                case "LB": bits |= UhidGamepad.LeftShoulder; break;
                case "RB": bits |= UhidGamepad.RightShoulder; break;
                case "LT": st.LeftTrigger = 1f; break;
                case "RT": st.RightTrigger = 1f; break;
                case "Back": bits |= UhidGamepad.Back; break;
                case "Start": bits |= UhidGamepad.Start; break;
                case "L3": bits |= UhidGamepad.LeftStick; break;
                case "R3": bits |= UhidGamepad.RightStick; break;
                case "Guide": bits |= UhidGamepad.Guide; break;
                case "DpadUp": up = true; break;
                case "DpadDown": down = true; break;
                case "DpadLeft": left = true; break;
                case "DpadRight": right = true; break;
            }
        }
        st.Buttons |= bits;

        // hat 取值：1=N 2=NE 3=E 4=SE 5=S 6=SW 7=W 8=NW 0=居中
        int hat = 0;
        if (up && right) hat = 2;
        else if (up && left) hat = 8;
        else if (down && right) hat = 4;
        else if (down && left) hat = 6;
        else if (up) hat = 1;
        else if (right) hat = 3;
        else if (down) hat = 5;
        else if (left) hat = 7;
        if (hat != 0) st.DpadHat = hat;
        return st;
    }

    public void Stop()
    {
        Volatile.Write(ref _acceptPackets, 0);
        try { Cast?.ResetStream(); } catch { }
        lock (_gpLock)
        {
            if (_gamepad != null)
            {
                _gamepad.StateChanged -= OnGamepadState;
                _gamepad.Dispose();
                _gamepad = null;
            }
            _pcGamepadOn = false;
            _keyGamepadOn = false;
            _keyHeld.Clear();
            _pcState = default;
            if (_gamepadCreated && Client.IsRunning && _uhidGamepad != null)
            {
                Span<byte> d = stackalloc byte[8];
                _uhidGamepad.BuildDestroy(d);
                Client.SendControl(d[..3]);
            }
            _gamepadCreated = false;
            _hasSentState = false;
        }
        Audio.Stop();
        _audioStarted = 0;
        Client.Stop();
        var dvr = Interlocked.Exchange(ref _sysdvr, null);
        try { dvr?.Stop(); } catch { }
        _switchMode = false;
        _decoder?.Dispose();
        _decoder = null;
        _pump?.Dispose();
        _pump = null;
        _renderer?.Dispose();
        _renderer = null;
    }

    public void SetAudioSettings(bool enabled, int latencyMs, int delayMs, float volume)
    {
        Audio.Enabled = enabled;
        Audio.DelayMs = delayMs;
        Audio.Volume = volume;
        if (Audio.LatencyMs != latencyMs && enabled)
        {
            Audio.LatencyMs = latencyMs;
            if (Interlocked.CompareExchange(ref _audioStarted, 0, 0) == 1) Audio.Start(48000, 2);
        }
        else Audio.LatencyMs = latencyMs;
    }

    private void OnPresented(RawFrame frame, long presentTs)
    {
        Stats.OnFramePresented(frame, presentTs);
        if (_clockSynced && frame.PtsUs > 0)
        {
            long now = Stopwatch.GetTimestamp();
            double localMs = now * 1000.0 / Stopwatch.Frequency;
            double est = localMs - _deviceClockOffsetMs - frame.PtsUs / 1000.0;
            if (est > 0 && est < 2000) Stats.SetE2E(est);
        }
        FrameArrived?.Invoke();
    }

    public void Dispose() => Stop();
}
