using System.Diagnostics;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Config;
using MuMuLink.Core.Input;
using MuMuLink.Core.Link;
using MuMuLink.Core.Scrcpy;
using MuMuLink.Core.Switch;
using MuMuLink.Core.Utils;

namespace MuMuLink.App;

public sealed class MainForm : Form
{
    private readonly AdbManager _adb;
    private readonly LinkSession _session;
    private AppConfig _cfg;
    private bool _resetting;   // 恢复初始设置中：关闭时跳过 SaveSettings，避免把旧配置写回去
    private readonly CliOptions _cli;

    private MenuStrip _menu = null!;
    private VideoPanel _video = null!;
    // 版本号只写在 csproj 的 <Version> 里，这里读出来拼到窗口标题和关于页
    private static readonly string AppVer =
        typeof(MainForm).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "";

    private StatusStrip _status = null!;
    private ToolStripStatusLabel _stMain = null!, _stFps = null!, _stLat = null!, _stRes = null!, _stBackend = null!;
    // 底栏左侧文字：普通是常规灰白；提示类加粗并用颜色区分（蓝=进度/说明，绿=成功，红=警告/不支持）
    private Font _stMainFont = null!, _stMainBoldFont = null!;
    private Theme.HudPanel _hud = null!;
    private SettingsPanel _settings = null!;
    private System.Windows.Forms.Timer _uiTimer = null!;

    // 菜单项（需要动态改文字/勾选状态）
    private ToolStripMenuItem _miConnect = null!, _miDevices = null!, _miAudio = null!,
                              _miWireless = null!, _miSwitch = null!, _miDisconnect = null!, _miScreenOff = null!, _miLsfg = null!, _miFsr = null!, _miHud = null!;
    // 菜单条右侧的安卓三大金刚键
    private ToolStripButton _btnBack = null!, _btnHome = null!, _btnRecents = null!;
    private readonly Dictionary<ToolStripButton, string> _navGlyphs = new();
    private readonly List<ToolStripMenuItem> _deviceItems = new();
    // 画面 → 一键设置 的子项（用来打勾显示当前档位）
    private readonly List<ToolStripMenuItem> _presetItems = new();
    // 设置类弹窗（非模态）：同一个弹窗已开着就激活它，不重复开
    private SettingsDialog? _audioDlg;
    private PictureAdvancedDialog? _pictureDlg;
    private OtherSettingsDialog? _otherDlg;
    // 全屏右键菜单：整个生命周期只建一次、只复用不销毁（见 ShowVideoContextMenu 注释）
    private ContextMenuStrip? _videoCtx;

    private AdbDevice? _selectedDevice;
    private bool _connected;
    // Switch（SysDVR 网络模式）会话状态：记下最近一次连的地址，切声音/自动重连时用
    private bool _switchMode;
    private string? _switchHost;
    private string? _switchSerial;
    private string? _switchVersion;
    // Switch 回桌面/暂停时 SysDVR 会停发视频帧：按“有没有新帧”判断，2.5 秒没新帧就提示，回游戏自动恢复
    private long _lastFrameTotal = -1;
    private long _switchFrameBase;      // 本次会话开始时的累计帧数，用来判断“连上后一帧都没出过”
    private long _lastFrameAtTs;
    private bool _switchPausedHintShown;
    private int _switchPauseHintStage; // 0=无提示 1=普通「没有画面」 2=连上后一帧都没有（疑游戏没开录屏）
    private bool _fullscreen;
    private bool _mouseDown;
    private bool _screenOn = true;
    private bool _autoFitWindow = true;
    private bool _applyingProfile;
    private long _lastStatsLogTs;
    private int _lastSessionW, _lastSessionH;
    // 实际输出到屏幕的帧率（按 Present 次数算；不开补帧≈源帧率，开启后≈源帧率×倍率）
    private long _lastOutPresent, _lastOutPresentTs;
    private double _outFps;

    public MainForm(string[] args)
    {
        _cli = CliOptions.Parse(args);
        _screenCliOverride = _cli.ScreenTarget;
        _cfg = AppConfig.Load();
        Lang.Set(_cfg.Language);
        if (_cli.DebugLog) Logger.MinLevel = Logger.Level.Debug;
        if (!string.IsNullOrEmpty(_cli.DecoderBackend)) _cfg.DecoderBackend = _cli.DecoderBackend;
        _autoFitWindow = _cfg.AutoFitWindow;

        Text = Lang.T($"MuMu Link - Android / PC 投屏工具（v{AppVer}）", $"MuMu Link - Android / PC Screen Mirroring (v{AppVer})");
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(Math.Max(900, _cfg.WindowWidth), Math.Max(560, _cfg.WindowHeight));
        MinimumSize = new Size(760, 480);
        KeyPreview = true;
        Icon = LoadAppIcon() ?? System.Drawing.SystemIcons.Application;
        Theme.Apply(this);
        MainMenuStrip = null;

        _adb = new AdbManager(_cfg.AdbPath);
        _session = new LinkSession(_adb, _cfg.ServerJarPath) { DecoderBackend = _cfg.DecoderBackend };
        _session.Disconnected += OnDisconnected;
        _session.SessionResized += OnSessionResized;
        // 窗口失焦时松开键盘手柄键，避免切出去后虚拟手柄卡键
        Deactivate += (_, _) => _session.ReleaseGamepadKeys();

        BuildUi();
        ApplyProfileToControls(_cfg.Current);
        SyncMenuChecks();

        _uiTimer = new System.Windows.Forms.Timer { Interval = 250 };
        _uiTimer.Tick += (_, _) => RefreshStats();
        _uiTimer.Start();

        Load += (_, _) => RefreshDevices();
        Shown += async (_, _) =>
        {
            if (!string.IsNullOrEmpty(_cli.SwitchTarget))
            {
                await ConnectSwitchAsync(_cli.SwitchTarget!);
                if (_cli.Maximize) WindowState = FormWindowState.Maximized;
                if (_cli.Fullscreen) ToggleFullscreen();
                return;
            }
            if (!(_cli.AutoConnect || _cfg.AutoConnect)) return;
            await ConnectAsync();
            if (_cli.Maximize) WindowState = FormWindowState.Maximized;
            if (_cli.EnableGamepad) _settings.EnableGamepad(true);
            if (_cli.Fullscreen) ToggleFullscreen();
            if (_cli.SelfTest) _ = Task.Run(RunSelfTestAsync);
        };
    }

    // ---------------- UI ----------------

    /// <summary>优先用随程序分发的 mulumink.ico，其次用 exe 内嵌图标。</summary>
    private static Icon? LoadAppIcon()
    {
        try
        {
            string local = Path.Combine(AppContext.BaseDirectory, "mumulink.ico");
            if (File.Exists(local)) return new Icon(local);
            string exe = Environment.ProcessPath ?? "";
            if (exe.Length > 0 && File.Exists(exe))
            {
                var ico = Icon.ExtractAssociatedIcon(exe);
                if (ico != null) return ico;
            }
        }
        catch (Exception e) { Logger.D("载入图标失败: " + e.Message); }
        return null;
    }

    private void ShowAbout()
    {
        // 布局全部按实际字体实测，不写死窗口高度：以前写死 460x262 + 正文框 108px，
        // 高 DPI / 英文文案下正文最后一行会被切掉（同 Notice 的教训）。
        const int margin = 24;
        const int contentW = 412;
        string bodyText = Lang.T(
            "作者：Hua Miller / MuMu SD\n\n" +
            "把安卓掌机的画面和声音低延迟投到电脑，\n" +
            "并可用电脑的键盘、鼠标、手柄反向操作掌机。\n" +
            "支持数据线与无线连接，无需 root。\n" +
            "另支持 Nintendo Switch（需装 SysDVR，只投游戏画面）。",
            "By Hua Miller / MuMu SD\n\n" +
            "Mirror your Android handheld's screen and audio to a PC with low latency,\n" +
            "and control it with your PC keyboard, mouse or gamepad.\n" +
            "Works over USB or Wi-Fi. No root required.\n" +
            "Also mirrors a modded Nintendo Switch with SysDVR (game video only).");
        var measured = TextRenderer.MeasureText(bodyText, Theme.UiFont, new Size(contentW, 0),
                                                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        int bodyH = Math.Max(20, measured.Height) + 6;

        using var f = new Form
        {
            Text = Lang.T("关于 MuMu Link", "About MuMu Link"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            MaximizeBox = false,
            MinimizeBox = false,
            AutoScaleMode = AutoScaleMode.None,
            BackColor = Theme.WindowBack,
            ForeColor = Theme.Text,
            Font = Theme.UiFont,
            Icon = Icon,
        };
        try
        {
            var pic = new PictureBox
            {
                Image = Icon.ToBitmap(),
                SizeMode = PictureBoxSizeMode.Zoom,
                Size = new Size(64, 64),
                Location = new Point(margin, 24),
                BackColor = Color.Transparent,
            };
            f.Controls.Add(pic);
        }
        catch { /* 图标不可用时只显文字 */ }

        var title = new Label
        {
            Text = "MuMu Link",
            AutoSize = true,
            Font = new Font("Microsoft YaHei UI", 15f, FontStyle.Bold),
            ForeColor = Theme.Accent,
            BackColor = Color.Transparent,
            Location = new Point(102, 24),
        };
        int titleH = title.PreferredSize.Height;
        var subtitle = new Label
        {
            Text = Lang.T($"Android / PC 投屏工具 · v{AppVer}", $"Android / PC Screen Mirroring · v{AppVer}"),
            AutoSize = true,
            ForeColor = Theme.TextDim,
            BackColor = Color.Transparent,
            Location = new Point(104, 24 + titleH + 2),
        };
        // 图标与标题副标题谁更高，分隔线就跟在谁下面
        int sepY = Math.Max(24 + 64, subtitle.Top + subtitle.PreferredSize.Height) + 12;
        var sep = new Panel
        {
            BackColor = Theme.Line,
            Location = new Point(margin, sepY),
            Size = new Size(contentW, 1),
        };
        int bodyTop = sepY + 14;
        var body = new Label
        {
            Text = bodyText,
            AutoSize = false,
            UseMnemonic = false,
            Size = new Size(contentW, bodyH),
            Location = new Point(margin, bodyTop),
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
        };
        int btnY = bodyTop + bodyH + 16;
        var ok = Theme.MakeButton(Lang.T("关闭", "Close"), 84);
        ok.Location = new Point(margin + contentW - 84, btnY);
        ok.DialogResult = DialogResult.OK;
        f.AcceptButton = ok;
        f.CancelButton = ok;
        f.Controls.AddRange(new Control[] { title, subtitle, sep, body, ok });
        f.ClientSize = new Size(margin + contentW + margin, btnY + 30 + 18);
        Theme.DarkTitleBar(f);
        f.ShowDialog(this);
    }

    private void BuildUi()
    {
        _menu = new MenuStrip
        {
            BackColor = Theme.BarBack,
            ForeColor = Theme.Text,
            Renderer = new ToolStripDarkRenderer(),
            Padding = new Padding(6, 2, 6, 2),
            GripStyle = ToolStripGripStyle.Hidden,
            Font = Theme.UiFont,
            Dock = DockStyle.Top,
        };
        BuildConnectMenu();
        BuildPictureMenu();
        BuildSoundMenu();
        BuildAboutMenu();
        BuildNavButtons();

        // 右侧参数面板：默认隐藏，从菜单打开
        _settings = new SettingsPanel();
        _settings.Build();
        _settings.Visible = false;
        _settings.Changed += () =>
        {
            _settings.ApplyTo(_cfg.Current);
            _cfg.AutoReconnect = _settings.AutoReconnectRequested;
            _cfg.Save();
            ApplyAllSettings();
            _ = EnsureAudioMatchesSessionAsync();
        };

        _video = new VideoPanel { Dock = DockStyle.Fill };
        _video.MouseDown += OnVideoMouseDown;
        _video.MouseMove += OnVideoMouseMove;
        _video.MouseUp += OnVideoMouseUp;
        _video.MouseWheel += OnVideoMouseWheel;
        _video.MouseLeave += (_, _) => { if (_mouseDown) ReleaseMouse(); };
        // 双击只负责“进入”全屏；全屏里双击不再退出（容易误触），退出请按 Esc 或右键菜单。
        // 没连上时双击引导页按钮不应误进全屏
        _video.DoubleClick += (_, _) => { if (!_fullscreen && _connected) ToggleFullscreen(); };
        _video.KeyDown += OnVideoKeyDown;
        _video.KeyUp += OnVideoKeyUp;
        _video.Resize += (_, _) =>
        {
            _session.NotifyRenderSize(_video.ClientSize.Width, _video.ClientSize.Height);
            PlaceHud();
        };

        _hud = new Theme.HudPanel();
        _hud.Visible = false;
        // HUD 是独立的分层小窗口（真半透明）：跟随主窗口移动/缩放/还原画面层时重新定位
        _video.LocationChanged += (_, _) => PlaceHud();
        Move += (_, _) => PlaceHud();

        _status = new StatusStrip
        {
            BackColor = Theme.BarBack,
            ForeColor = Theme.TextDim,
            SizingGrip = false,
            Padding = new Padding(10, 2, 10, 2),
        };
        _stMain = new ToolStripStatusLabel(Lang.T("未连接", "Not connected")) { ForeColor = Theme.Text, Spring = true, TextAlign = ContentAlignment.MiddleLeft };
        _stMainFont = _stMain.Font;
        _stMainBoldFont = new Font(_stMainFont, FontStyle.Bold);
        _stFps = new ToolStripStatusLabel("FPS -") { ForeColor = Theme.Value };
        _stLat = new ToolStripStatusLabel(Lang.T("管线 - ms", "Pipeline - ms")) { ForeColor = Theme.Value };
        _stRes = new ToolStripStatusLabel("-") { ForeColor = Theme.TextDim };
        _stBackend = new ToolStripStatusLabel("-") { ForeColor = Theme.TextDim };
        _status.Items.AddRange(new ToolStripItem[] { _stMain, _stFps, _stLat, _stRes, _stBackend });

        // WinForms 停靠布局按 z 序从后往前处理，而 Controls.Add 是先加的在前（index 小）。
        // 所以：Fill 的画面必须第一个加，菜单/侧栏/状态栏后加，它们才能“挖走”边缘而不是盖在画面上。
        Controls.Add(_video);
        Controls.Add(_settings);
        Controls.Add(_status);
        Controls.Add(_menu);
        MainMenuStrip = _menu;
        ShowIdleHint();
    }

    private ToolStripMenuItem Top(string text)
    {
        var mi = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
        _menu.Items.Add(mi);
        return mi;
    }

    private static ToolStripMenuItem Item(string text, EventHandler? onClick = null)
    {
        var mi = new ToolStripMenuItem(text) { ForeColor = Theme.Text };
        if (onClick != null) mi.Click += onClick;
        return mi;
    }

    // 菜单结构（2026-12-29 晚重设）：只留四个顶级菜单「连接 / 画面 / 声音 / 关于」，
    // 每个菜单都只有几条；所有细则收进各自的“高级设置”，备用设置收进「关于 → 高级设置」。

    private void BuildConnectMenu()
    {
        var root = Top(Lang.T("连接", "Connect"));

        // 四个动作各一个入口，用户不需要理解“设备列表/刷新/选设备”这些中间概念：
        // 点有线就教他插线开调试，点无线就自动把整套开通做完，断开和环境检查各管各的。
        _miConnect = Item(Lang.T("有线连接", "Connect via USB"), async (_, _) => await ConnectWiredAsync());
        _miConnect.ShortcutKeys = Keys.F5;
        _miConnect.ToolTipText = Lang.T(
            "用数据线连接掌机。第一次需要插线：要在掌机上点「允许 USB 调试」",
            "Plug the device in with a USB cable. The first time, tap \"Allow USB debugging\" on the device.");
        root.DropDownItems.Add(_miConnect);

        _miWireless = Item(Lang.T("无线连接", "Connect over Wi-Fi"), async (_, _) => await WirelessMenuClickAsync());
        _miWireless.ToolTipText = Lang.T(
            "不用线也能玩。第一次要插着线开通一下，以后只要掌机没重启就不用插了",
            "Stream without a cable. Plug in once to enable it; no cable needed afterwards until the device restarts.");
        root.DropDownItems.Add(_miWireless);

        // Nintendo Switch（破解版 + SysDVR，网络接收模式）：只投游戏画面 720p30 + 声音
        _miSwitch = Item(Lang.T("连接 Switch", "Connect Switch"), async (_, _) => await ConnectSwitchInteractiveAsync());
        _miSwitch.ToolTipText = Lang.T(
            "连 Nintendo Switch（破解版，已装 SysDVR 并设成「TCP 桥接」模式）：弹窗上半部分是图文教程，下半部分自动搜局域网或手动填 IP，只投游戏画面 720p30，带声音",
            "Connect a modded Nintendo Switch running SysDVR in TCP Bridge mode: the dialog shows an illustrated guide on top and searches the LAN (or takes a manual IP) below; game video only at 720p30, with audio");
        root.DropDownItems.Add(_miSwitch);

        _miDisconnect = Item(Lang.T("断开连接", "Disconnect"), (_, _) => ConfirmDisconnect());
        _miDisconnect.Enabled = false;
        root.DropDownItems.Add(_miDisconnect);

        var check = Item(Lang.T("快捷检查", "Quick check"), (_, _) => ShowEnvCheck());
        check.ToolTipText = Lang.T("检查电脑、数据线和掌机设置，能自动修的给出一键修复",
            "Checks PC, cable and device settings; offers one-click fixes where possible.");
        root.DropDownItems.Add(check);

        // 多台设备才露出来；打开菜单时自动刷新列表，所以不再单独设“刷新设备”项
        _miDevices = new ToolStripMenuItem(Lang.T("换一台设备", "Switch device")) { ForeColor = Theme.Text, Visible = false };
        root.DropDownItems.Add(_miDevices);

        root.DropDownItems.Add(new ToolStripSeparator());

        // 退出：一次做完断开 → 关掉 adb → 关闭程序，不让 adb 进程留在后台
        var exit = Item(Lang.T("退出", "Quit"), (_, _) => ExitApp());
        exit.ToolTipText = Lang.T("断开当前连接、关闭后台 adb 进程并退出程序",
            "Disconnect, stop the background adb process and quit");
        root.DropDownItems.Add(exit);

        root.DropDownOpening += (_, _) => RefreshDevicesMenuAsync();
    }

    /// <summary>退出程序：先断开当前连接（停会话），再收掉自己拉起的 adb 进程，最后关主窗口退出。</summary>
    private void ExitApp()
    {
        try { Disconnect(); } catch (Exception e) { Logger.W("退出前断开失败: " + e.Message); }
        try { _adb.ShutdownOwnServer(); } catch { }
        Close();
    }

    /// <summary>
    /// 有线连接：上半部分图文教程，下半部分列出插着的掌机，选中后连接（仿「连接 Switch」）。
    /// </summary>
    private async Task ConnectWiredAsync()
    {
        if (_connected)
        {
            StatusBad(_connected && _switchMode
                ? Lang.T("当前连着 Nintendo Switch（SysDVR）：有线连接只给安卓掌机用，要切换请先点「连接 → 断开连接」",
                         "Connected to a Nintendo Switch (SysDVR): USB connection is for Android devices; choose Connect → Disconnect first")
                : Lang.F("已经连上了（{0}）；要重新连先点「连接 → 断开连接」", "Already connected ({0}); disconnect first to reconnect",
                         _session.DeviceName.Length > 0 ? _session.DeviceName : (_selectedDevice?.Model ?? "")));
            return;
        }

        var pick = AndroidConnectDialog.Show(this, AndroidGuideMode.Wired, () => _adb.ListDevices(), null, null, 0);
        _video.Invalidate();   // 弹窗盖过画面区，关掉后主动重绘，恢复引导页按钮的命中矩形
        if (pick == null) { Status(Lang.T("未连接", "Not connected")); return; }
        if (pick.Action == AndroidConnectAction.WiredDevice && pick.Device != null) await ConnectVia(pick.Device);
    }

    /// <summary>
    /// 无线连接菜单入口：先弹图文指导（上半图文、下半设备列表+按钮）。
    /// “用数据线开通并连接”交给现成的一键流程 WirelessOneShotAsync；选列表/填地址则直接连这个地址。
    /// </summary>
    private async Task WirelessMenuClickAsync()
    {
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("当前连着 Switch（SysDVR）：无线连接是安卓掌机的功能；要连掌机请先点「连接 → 断开连接」",
                             "Connected to a Switch (SysDVR): Connect over Wi-Fi is for Android devices; choose Connect → Disconnect first"));
            return;
        }
        int port = _cfg.WifiPort > 0 ? _cfg.WifiPort : WirelessPort;
        var pick = AndroidConnectDialog.Show(this, AndroidGuideMode.Wireless, () => _adb.ListDevices(), () => _adb.MdnsServices(), _cfg.WifiIp, port);
        _video.Invalidate();   // 弹窗盖过画面区，关掉后主动重绘，恢复引导页按钮的命中矩形
        if (pick == null) return;
        if (pick.Action == AndroidConnectAction.WirelessEnableViaUsb)
        {
            await WirelessOneShotAsync();
            return;
        }
        if (pick.Action == AndroidConnectAction.WirelessAddress && !string.IsNullOrEmpty(pick.Host))
        {
            if (_connected) Disconnect();
            await ConnectWirelessAddressAsync(pick.Host!, pick.Port);
        }
    }

    /// <summary>直接连一个无线地址（弹窗选/填的）；失败给提示。复用 TryWirelessAsync 的成功判定与会话建立。</summary>
    private async Task ConnectWirelessAddressAsync(string host, int port)
    {
        string[] steps =
        {
            Lang.T("连接掌机", "Connecting to device"),
            Lang.T("打开画面", "Opening the video stream"),
        };
        BeginBusy(Lang.T("正在用无线连接…", "Connecting over Wi-Fi…"),
            Lang.F("正在连接 {0}:{1}…", "Connecting to {0}:{1}…", host, port), "", steps, 0);
        bool ok = await TryWirelessAsync(host, port, connectStep: 0, openStep: 1);
        if (ok) { EndBusy(); return; }
        EndBusy();
        ShowIdleHint();
        Notice.Show(this,
            Lang.F("连不上 {0}:{1}。\n\n最常见：掌机和电脑不在同一个 Wi-Fi；或掌机没开无线监听（可点「用数据线开通并连接」让程序自动开通）。",
                   "Cannot connect to {0}:{1}.\n\nMost common: the device and PC are not on the same Wi-Fi, or wireless isn't enabled (use \"Enable over USB and connect\").", host, port),
            Lang.T("无线连接", "Wi-Fi connection"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task<AdbDevice?> QueryUsbAsync()
    {
        AdbDevice? found = null;
        await Task.Run(() =>
        {
            try { found = _adb.ListDevices().FirstOrDefault(d => d.State == "device" && d.IsUsb); }
            catch (Exception e) { Logger.W("查设备失败: " + e.Message); }
        });
        return found;
    }

    private async Task ConnectVia(AdbDevice dev)
    {
        _selectedDevice = dev;
        await ConnectAsync();
    }

    /// <summary>
    /// 「连接 → 连接 Switch」：弹窗上半部分直接内嵌图文教程，下半部分搜设备（自动搜索 + 手动 IP），选中后连接。
    /// </summary>
    private async Task ConnectSwitchInteractiveAsync()
    {
        if (_connected)
        {
            StatusBad(_switchMode
                ? Lang.T("已经连着 Switch 了；要重新连先点「连接 → 断开连接」", "Already connected to a Switch; choose Connect → Disconnect first to reconnect")
                : Lang.T("已经连着掌机了；要连 Switch 先点「连接 → 断开连接」", "Already connected; choose Connect → Disconnect first to connect a Switch"));
            return;
        }
        var dev = SwitchConnectDialog.Show(this, _cfg.SwitchIp);
        if (dev == null) return;
        await ConnectSwitchAsync(dev.Host, dev.Serial, dev.Version);
    }

    /// <summary>
    /// 连接 Nintendo Switch（SysDVR 网络接收模式）。画面固定 1280×720 H.264，声音是 48kHz 立体声 PCM；
    /// 不需要 adb，也不支持触屏/按键注入和遥控熄屏。
    /// </summary>
    private async Task ConnectSwitchAsync(string host, string? serial = null, string? version = null)
    {
        if (_connected) return;
        _miConnect.Enabled = false;
        _miWireless.Enabled = false;
        _miSwitch.Enabled = false;
        bool ownBusy = !_video.Busy;
        if (ownBusy)
        {
            BeginBusy(Lang.T("正在连接 Nintendo Switch…", "Connecting to Nintendo Switch…"),
                Lang.F("正在连接 {0}…", "Connecting to {0}…", host),
                Lang.T("Switch 上的 SysDVR 需要已点「TCP 桥接」模式", "SysDVR on the Switch must be set to TCP Bridge mode"),
                new[] { Lang.T("连接 Switch", "Connecting to Switch"), Lang.T("打开画面", "Opening the video stream") }, 0);
        }
        double[] stageFrac = { 0.3, 0.75 };
        int stage = 0;
        var progress = new Progress<string>(s =>
        {
            double frac = stageFrac[Math.Min(stage++, stageFrac.Length - 1)];
            if (_video.Busy) BusyStep(s, progress: frac);
            else StatusInfo(s);
        });
        try
        {
            var opts = BuildOptions();
            ApplyLsfgToSession();
            _session.SetUpscale(_cfg.Current.FsrEnabled);
            _session.SetFsrSharpness(_cfg.Current.FsrSharpness);
            IntPtr hwnd = _video.RenderHandle;   // 在 UI 线程取好视频子窗口句柄再交给后台线程
            await Task.Run(() => _session.StartSwitchAsync(host, opts, hwnd, progress, default, serial, version)
                                  .WaitAsync(TimeSpan.FromSeconds(30)));
            ClearScreenHint();
            _connected = true;
            _switchMode = true;
            _switchHost = host;
            _switchSerial = serial;
            _switchVersion = version;
            ResetSwitchPauseWatch();
            _screenOn = true;
            _cfg.SwitchIp = host;
            _cfg.Save();
            StatusOk(Lang.T("已连接 Nintendo Switch（SysDVR）", "Connected to Nintendo Switch (SysDVR)"));
            _miDisconnect.Enabled = true;
            // Switch 不支持远程按键：按钮保持可点（点一下底栏红字说明），图标文字用灰蓝色区分
            SetNavEnabled(true, dim: true);
            _hud.Visible = _cfg.Hud;
            _video.Focus();
            _session.NotifyRenderSize(_video.ClientSize.Width, _video.ClientSize.Height);
            ApplyAllSettings();
            SyncScreenMenuCheck();
        }
        catch (Exception e)
        {
            StatusBad(Lang.T("连接失败", "Connection failed"));
            Logger.E("Switch 连接失败", e);
            if (ownBusy)
            {
                EndBusy();
                ShowIdleHint();
            }
            Notice.Show(this, Lang.T("连接 Switch 失败：\n\n", "Failed to connect to the Switch:\n\n") + (e.InnerException?.Message ?? e.Message) +
                Lang.T("\n\n请检查：\n1) Switch 上的 SysDVR 已点「TCP 桥接」且正在运行\n2) 电脑和 Switch 在同一个局域网（PC 开 VPN 时别让 9911/9922 端口走代理）\n3) 电脑防火墙没有拦 MuMuLink\n4) 电脑上没有同时开着官方 SysDVR 客户端占用连接",
                       "\n\nPlease check:\n1) SysDVR on the Switch is running in TCP Bridge mode\n2) PC and Switch are on the same LAN (if a VPN is active, keep ports 9911/9922 off the proxy)\n3) The PC firewall is not blocking MuMuLink\n4) The official SysDVR client is not holding the connection at the same time"),
                "MuMu Link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _session.Stop();
        }
        finally
        {
            _miConnect.Enabled = true;
            _miWireless.Enabled = true;
            _miSwitch.Enabled = true;
        }
    }

    private void BuildPictureMenu()
    {
        var root = Top(Lang.T("画面", "Picture"));

        // 一键设置：只给两个最常用的档位（画质 / 速度），各自对应一个内置预设，不用懂参数
        var quick = new ToolStripMenuItem(Lang.T("一键设置", "Quick presets")) { ForeColor = Theme.Text };
        (string Zh, string En, string Preset, string HintZh, string HintEn)[] presets =
        {
            ("画质优先", "Best quality", "高清",
             "画面最清楚（数据量最大）。网络和电脑够好时选它",
             "Sharpest picture (highest bandwidth). Pick when network and PC are fast."),
            ("速度优先", "Lowest latency", "极限低延迟",
             "反应最快、最跟手（画面质量略低）",
             "Fastest response (slightly lower quality)."),
        };
        foreach (var p in presets)
        {
            var it = new ToolStripMenuItem(Lang.T(p.Zh, p.En))
            {
                ForeColor = Theme.Text,
                CheckOnClick = false,
                Tag = p.Preset,
                ToolTipText = Lang.T(p.HintZh, p.HintEn),
            };
            it.Click += (_, _) => SelectPreset(p.Preset, Lang.T(p.Zh, p.En));
            _presetItems.Add(it);
            quick.DropDownItems.Add(it);
        }
        root.DropDownItems.Add(quick);

        // 显示实时数据（HUD）：常用开关，直接放画面菜单根上（全屏右键菜单是整棵克隆，自动带上）
        _miHud = Item(Lang.T("显示实时数据", "Show live stats"), (_, _) => ToggleHud());
        _miHud.Checked = _cfg.Hud;
        _miHud.ToolTipText = Lang.T("在画面上叠加帧率、延迟、码率等实时数据（位置在「高级设置」里选）",
            "Overlay FPS, latency, bitrate and more on the picture (the corner is set in Advanced settings)");
        root.DropDownItems.Add(_miHud);

        // 熄灭掌机屏幕：默认打开（连接后自动熄屏），点击立即切换并记成下次连接的默认
        _miScreenOff = new ToolStripMenuItem(Lang.T("熄灭掌机屏幕", "Turn device screen off"))
        {
            ForeColor = Theme.Text,
            CheckOnClick = false,
            ToolTipText = Lang.T("默认打开：连接后自动熄灭掌机屏幕；点击立即切换，投屏和操作不受影响。",
                "On by default: turns the device screen off on connect. Click to toggle immediately; mirroring and controls keep working."),
        };
        _miScreenOff.Click += (_, _) => SetDeviceScreenOff(!_miScreenOff.Checked, persist: true);
        root.DropDownItems.Add(_miScreenOff);

        // 掌机输出分辨率：改掌机本身的显示分辨率（wm size/density），常用所以直接放根菜单；弹窗里有预设和「恢复原始」
        var miRes = Item(Lang.T("掌机输出分辨率…", "Device output resolution…"), (_, _) => ShowDeviceResolutionDialog(this));
        miRes.ToolTipText = Lang.T("改掌机自己的显示分辨率：调高更清晰、调低更流畅，可一键恢复原始。",
            "Change the device's own screen resolution: higher = sharper, lower = faster, restorable.");
        root.DropDownItems.Add(miRes);

        // 帧生成（补帧）：在电脑上用 LSFG 把两张画面之间插上中间帧，默认关；具体目标帧率/倍率在「高级设置」里
        _miLsfg = Item(Lang.T("帧生成（补帧 2x）", "Frame generation (2x)"), (_, _) => ToggleLsfg());
        _miLsfg.Checked = _cfg.LsfgEnabled;
        _miLsfg.ToolTipText = Lang.T(
            "在电脑上把两张画面之间插上中间帧，30~40 帧的游戏能顺到 60~80 帧（需自备正版 Lossless.dll，即「小黄鸭」Lossless Scaling；开启后延迟会稍微增加一点）",
            "Generates in-between frames on the PC so 30-40 fps games look like 60-80 fps (needs your own Lossless.dll from Lossless Scaling; adds a little latency)");
        root.DropDownItems.Add(_miLsfg);

        // 超分辨率（FSR 1.0）：默认关，视口比源大时把低分辨率画面自适应放大到窗口，代替普通拉伸；「画质优先」一键设置会打开
        _miFsr = Item(Lang.T("超分辨率（FSR）", "Super resolution (FSR)"), (_, _) => ToggleFsr());
        _miFsr.Checked = _cfg.Current.FsrEnabled;
        _miFsr.ToolTipText = Lang.T(
            "把低分辨率画面智能放大到窗口大小，比普通拉伸更清楚、边缘更利（窗口比画面小时自动不启用）。锐化强度在「高级设置」里的「超分锐化」调；默认关，选「一键设置 → 画质优先」会自动打开",
            "Upscales the low-res picture to the window with edge-aware scaling (only when the window is larger than the source). Sharpening is set by FSR sharpness in Advanced settings; off by default, turned on by Quick presets → Best quality");
        root.DropDownItems.Add(_miFsr);

        // 高级设置：不再套二级菜单，点开就是一个弹窗，画面相关的全部选项都在里面
        var adv = Item(Lang.T("高级设置…", "Advanced settings…"), (_, _) => OpenPictureAdvancedDialog());
        adv.ToolTipText = Lang.T("画面编码、显示效果、掌机分辨率、投屏屏幕、实时数据等，点开一个弹窗全都在里面",
            "Video encoding, display, device resolution, mirrored screen, live stats and more in one dialog");
        root.DropDownItems.Add(adv);
    }


    private void BuildSoundMenu()
    {
        var root = Top(Lang.T("声音", "Sound"));
        _miAudio = Item(Lang.T("使用设备声音", "Play device audio"), async (_, _) =>
        {
            bool on = !_cfg.Current.AudioEnabled;
            _cfg.Current.AudioEnabled = on;
            _miAudio.Checked = on;
            _settings.LoadFrom(_cfg.Current);     // 右侧面板里的“打开声音”一起同步
            _cfg.Save();
            ApplyAudioSettings();
            if (!_connected)
            {
                StatusOk(on ? Lang.T("声音已开，连接后电脑就会出声", "Sound on; audio will play on the PC once connected")
                            : Lang.T("声音已关，连接后声音留在掌机", "Sound off; audio stays on the device when connected"));
                return;
            }
            if (SessionAudioMatches)
            {
                StatusOk(on ? Lang.T("声音已开", "Sound on") : Lang.T("声音已关", "Sound off"));
                return;
            }
            await SwitchAudioAsync(on);
        });
        _miAudio.Checked = _cfg.Current.AudioEnabled;
        _miAudio.ToolTipText = Lang.T("把掌机的声音通过电脑播放（勾上/取消立即切换，画面会闪一下）", "Play the device sound through this PC (toggles immediately; the picture blinks briefly)");
        root.DropDownItems.Add(_miAudio);
        var adv = Item(Lang.T("声音设置…", "Audio settings…"), (_, _) => OpenSettingsDialog("声音"));
        adv.ToolTipText = Lang.T("打开声音、缓冲、延后、音量（立即生效）", "Enable sound, buffer, delay, volume (applies immediately)");
        root.DropDownItems.Add(adv);
    }

    private void BuildAboutMenu()
    {
        var root = Top(Lang.T("关于", "About"));
        root.DropDownItems.Add(Item(Lang.T("帮助", "Help"), (_, _) => Notice.Show(this,
            Lang.T(
            "鼠标：左键按下拖动 = 手指点击/滑动；滚轮 = 滚动\n" +
            "键盘：先点一下画面再按，方向键、字母、数字、Enter、Esc 都会传到掌机\n" +
            "按键设置：关于 → 其他设置… → 按键设置…，可把电脑键盘当手柄用（支持 Xbox 和 Switch 布局）\n" +
            "掌机分辨率：画面 → 掌机输出分辨率…，可调高更清晰或调低更流畅，能一键恢复原始\n" +
            "投屏屏幕：画面 → 高级设置… → 投屏屏幕，折叠机合盖时自动投外屏、展开投内屏，也可固定选一块\n" +
            "设备按键：菜单最右边的 返回 / 主页 / 多任务（F1 = 返回，F2 = 主页）\n" +
            "全屏：F11 或双击画面进入；全屏时 Esc 退出，右键弹出菜单，鼠标推到屏幕最上方也会浮出菜单（移开 3 秒自动收起）\n" +
            "其他：F3 掌机熄屏（画面 → 熄灭掌机屏幕，默认连接后自动熄屏），F5 有线连接\n" +
            "Switch：需在 Switch（破解版）上装 SysDVR 并点「TCP 桥接」模式，再点「连接 → 连接 Switch」（弹窗里有设置向导）；只投游戏画面 720p30，触屏/按键/熄屏不支持，请直接用 Switch 手柄玩\n\n" +
            "不知道画面怎么调？先点「画面 → 一键设置」，画质优先 / 速度优先选一个；还不够再进「画面 → 高级设置…」细调。",
            "Mouse: hold left button and drag = tap/swipe; wheel = scroll\n" +
            "Keyboard: click the picture first, then arrow keys, letters, digits, Enter, Esc are sent to the device\n" +
            "Key mapping: About → Other settings… → Key mapping… lets the PC keyboard act as a gamepad (Xbox and Switch layouts)\n" +
            "Device resolution: Picture → Device output resolution… (higher = sharper, lower = faster, restorable)\n" +
            "Mirrored screen: Picture → Advanced settings… → Mirrored screen (foldables follow the lit screen, cover or main; or pin one)\n" +
            "Device keys: Back / Home / Recents at the right of the menu bar (F1 = Back, F2 = Home)\n" +
            "Fullscreen: F11 or double-click to enter; in fullscreen press Esc to exit, right-click for the menu, or move the mouse to the top edge to reveal it (hides after 3s)\n" +
            "Other: F3 toggles device screen (Picture → Turn device screen off, on by default when connecting), F5 connect via USB\n" +
            "Switch: install SysDVR on a modded Switch, set it to TCP Bridge mode, then choose Connect → Connect Switch (the dialog has a setup guide); game video only at 720p30, input/touch/screen-off are not supported (use the Switch itself)\n\n" +
            "Not sure what to tune? Try Picture → Quick presets first (Best quality / Lowest latency); for finer control open Picture → Advanced settings…."),
            Lang.T("帮助", "Help"), MessageBoxButtons.OK, MessageBoxIcon.Information)));

        // 其他设置：不再套二级菜单，原先「高级设置」里的全部内容收进一个弹窗
        var other = Item(Lang.T("其他设置…", "Other settings…"), (_, _) => OpenOtherSettingsDialog());
        other.ToolTipText = Lang.T("操作方式、按键设置、掌机行为和排查工具，点开一个弹窗全都在里面",
            "Controls, key mapping, device behavior and troubleshooting tools in one dialog");
        root.DropDownItems.Add(other);

        root.DropDownItems.Add(new ToolStripSeparator());

        // 语言：改完存 config.json 并重启一次（界面文字在构建时就按语言取好）
        var lang = new ToolStripMenuItem(Lang.T("语言 / Language", "Language / 语言")) { ForeColor = Theme.Text };
        var miZh = Item("简体中文", (_, _) => SwitchLanguage("zh"));
        miZh.Checked = !Lang.IsEn;
        var miEn = Item("English", (_, _) => SwitchLanguage("en"));
        miEn.Checked = Lang.IsEn;
        lang.DropDownItems.Add(miZh);
        lang.DropDownItems.Add(miEn);
        root.DropDownItems.Add(lang);

        root.DropDownItems.Add(new ToolStripSeparator());

        // 恢复初始设置：写回一份出厂默认配置并重启（保留当前语言，免得换语言带来陌生菜单）
        var reset = Item(Lang.T("恢复初始设置…", "Reset to defaults…"), (_, _) => ResetAllSettings());
        reset.ToolTipText = Lang.T("把所有设置恢复出厂默认值并重启（保留当前语言）",
            "Restore every setting to factory defaults and restart (keeps the current language)");
        root.DropDownItems.Add(reset);

        root.DropDownItems.Add(Item(Lang.T("关于", "About"), (_, _) => ShowAbout()));
    }

    /// <summary>恢复初始设置：确认后用一份出厂默认配置覆写 config.json，然后重启程序。</summary>
    private void ResetAllSettings()
    {
        var r = Notice.Show(this,
            Lang.T(
                "会把所有设置恢复到出厂初始值（画质、声音、按键映射、补帧、无线记录等），并重启程序。\n当前语言会保留。已连接的设备会断开，需要重新连接。\n\n确定继续吗？",
                "This restores every setting to factory defaults (picture, audio, key mapping, frame generation, saved wireless, etc.) and restarts the app.\nThe current language is kept. Any connected device will disconnect.\n\nContinue?"),
            Lang.T("恢复初始设置", "Reset to defaults"),
            MessageBoxButtons.YesNo, MessageBoxIcon.Warning);
        if (r != DialogResult.Yes) return;

        _resetting = true;
        try { Disconnect(); } catch { }
        var fresh = AppConfig.CreateDefault();
        fresh.Language = _cfg.Language;   // 语言不重置，避免重启后菜单变成用户不认识的语言
        _cfg = fresh;
        _cfg.Save();
        try
        {
            if (Environment.ProcessPath is { } exe)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception e) { Logger.W("重启失败: " + e.Message); }
        Close();
    }

    /// <summary>切换界面语言：写入配置后重启程序（已连接的画面会断开，需重新连接）。</summary>
    private void SwitchLanguage(string lang)
    {
        if ((lang == "en") == Lang.IsEn) return;
        // 界面文字是构建时按语言取好的，换语言最稳的办法是重开一次程序
        _cfg.Language = lang;
        _cfg.Save();
        try
        {
            if (Environment.ProcessPath is { } exe)
                Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        }
        catch (Exception e) { Logger.W("重启失败: " + e.Message); }
        Close();
    }

    private void ShowEnvCheck()
    {
        using var dlg = new EnvDialog(() => EnvChecker.Run(_adb, _cfg));
        dlg.ShowDialog(this);
        RefreshDevices();
    }

    /// <summary>
    /// 菜单条右侧的安卓三大金刚键（返回 / 主页 / 多任务）。
    /// Alignment=Right 是“后加的靠左”，所以插入顺序要倒过来，才能得到
    /// 分隔线 | 设备按键 | 返回 | 主页 | 多任务 这个视觉顺序。
    /// 不用普通菜单文字样式：那样跟“设备/视图…”看不出区别，用户不知道能点（靠 ToolStripDarkRenderer 画圆角底）。
    /// </summary>
    private void BuildNavButtons()
    {
        _btnRecents = NavButton(Lang.T("多任务", "Recents"), "recents", Lang.T("打开最近任务（概览）", "Open recents (overview)"), AndroidKey.AppSwitch);
        _btnHome = NavButton(Lang.T("主页", "Home"), "home", Lang.T("回到掌机桌面", "Go to device home screen"), AndroidKey.Home);
        _btnBack = NavButton(Lang.T("返回", "Back"), "back", Lang.T("返回上一屏", "Go back"), AndroidKey.Back);
        var caption = new ToolStripLabel(Lang.T("设备按键", "Device keys"))
        {
            Alignment = ToolStripItemAlignment.Right,
            ForeColor = Theme.TextDim,
            Font = Theme.UiFont,
            Margin = new Padding(8, 4, 6, 2),
            ToolTipText = Lang.T("相当于掌机上的返回 / 主页 / 多任务三个键（全屏时菜单隐藏，用 F1 返回 / F2 主页）",
                "Same as the device's Back / Home / Recents keys (when the menu is hidden in fullscreen use F1 / F2)"),
        };
        _menu.Items.Add(_btnRecents);
        _menu.Items.Add(_btnHome);
        _menu.Items.Add(_btnBack);
        _menu.Items.Add(caption);
        _menu.Items.Add(new ToolStripSeparator { Alignment = ToolStripItemAlignment.Right });
        SetNavEnabled(false);
    }

    private ToolStripButton NavButton(string text, string glyph, string tip, int keycode)
    {
        var b = new ToolStripButton(text)
        {
            Alignment = ToolStripItemAlignment.Right,
            Tag = "navkey",
            DisplayStyle = ToolStripItemDisplayStyle.ImageAndText,
            Image = Theme.MakeKeyGlyph(glyph, 15, Theme.Accent),
            ImageScaling = ToolStripItemImageScaling.None,
            TextImageRelation = TextImageRelation.ImageBeforeText,
            ForeColor = Theme.Accent,
            Font = Theme.UiBold,
            AutoToolTip = true,
            ToolTipText = tip,
            Padding = new Padding(7, 1, 8, 2),
            Margin = new Padding(3, 2, 2, 2),
        };
        b.Click += (_, _) => SendAndroidKey(keycode);
        _navGlyphs[b] = glyph;
        return b;
    }

    /// <summary>完整的一次按键：按下再抬起，只发 DOWN 会让系统以为键被一直按着。</summary>
    private void SendAndroidKey(int keycode)
    {
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("Switch 不支持远程按键（返回 / 主页 / 多任务），请直接用 Switch 机身按键",
                             "Remote keys (Back / Home / Recents) are not supported on Switch; use the Switch buttons directly"));
            return;
        }
        if (!_connected) { StatusBad(Lang.T("未连接，按键没有生效", "Not connected; key was not sent")); return; }
        _session.SendKey(ControlMsg.ActionDown, keycode);
        _session.SendKey(ControlMsg.ActionUp, keycode);
    }

    /// <summary>开关顶部右侧的返回/主页/多任务键；dim=true 时仍可点击，但图标和文字变灰蓝（Switch 模式点它只给红字说明）。</summary>
    private void SetNavEnabled(bool on, bool dim = false)
    {
        _btnBack.Enabled = on;
        _btnHome.Enabled = on;
        _btnRecents.Enabled = on;
        var tint = on && !dim ? Theme.Accent : Theme.TextDim;
        // 置灰时连图标一起变，否则蓝图标会让用户以为还能点
        foreach (var kv in _navGlyphs)
        {
            kv.Key.Image?.Dispose();
            kv.Key.Image = Theme.MakeKeyGlyph(kv.Value, 15, tint);
        }
        _btnBack.ForeColor = tint;
        _btnHome.ForeColor = tint;
        _btnRecents.ForeColor = tint;
    }

    private void OpenSettingsDialog(string section)
    {
        // 非模态弹窗：同一个弹窗已开着就激活它，不重复开
        if (_audioDlg is { IsDisposed: false }) { _audioDlg.Activate(); return; }
        SettingsDialog dlg = null!;
        dlg = new SettingsDialog(_cfg, section, () => ApplyFromSettingsDialog(dlg.Panel));
        dlg.FormClosed += (_, _) => { if (ReferenceEquals(_audioDlg, dlg)) _audioDlg = null; };
        _audioDlg = dlg;
        dlg.Show(this);
    }

    private void OpenPictureAdvancedDialog()
    {
        if (_pictureDlg is { IsDisposed: false }) { _pictureDlg.Activate(); return; }
        var dlg = new PictureAdvancedDialog(this);
        dlg.FormClosed += (_, _) => { if (ReferenceEquals(_pictureDlg, dlg)) _pictureDlg = null; };
        _pictureDlg = dlg;
        dlg.Show(this);
    }

    private void OpenOtherSettingsDialog()
    {
        if (_otherDlg is { IsDisposed: false }) { _otherDlg.Activate(); return; }
        var dlg = new OtherSettingsDialog(this);
        dlg.FormClosed += (_, _) => { if (ReferenceEquals(_otherDlg, dlg)) _otherDlg = null; };
        _otherDlg = dlg;
        dlg.Show(this);
    }

    /// <summary>设置弹窗每改一项：写回配置、应用到当前会话，并同步右侧面板和菜单勾选。</summary>
    internal void ApplyFromSettingsDialog(SettingsPanel view)
    {
        view.ApplyTo(_cfg.Current);
        // auto-reconnect 不在 LinkProfile 里，只有弹窗里真有这一项时才覆写
        if (view.HasSetting("autorc"))
        {
            _cfg.AutoReconnect = view.AutoReconnectRequested;
            _settings._cfgAutoReconnect = _cfg.AutoReconnect;
        }
        ApplyAllSettings();
        _cfg.Save();
        SyncMenuChecks();
        if (_settings.Visible) _settings.LoadFrom(_cfg.Current);
        _ = EnsureAudioMatchesSessionAsync();
    }

    internal void OpenInExplorer(string dir)
    {
        try
        {
            Directory.CreateDirectory(dir);
            Process.Start(new ProcessStartInfo("explorer.exe", dir) { UseShellExecute = true });
        }
        catch (Exception e) { Logger.W("打开目录失败: " + e.Message); }
    }

    private bool _screenOnState => _screenOn;

    private static void Unused() { }

    private void ApplyProfileToControls(LinkProfile p)
    {
        _applyingProfile = true;
        try
        {
            _settings._cfgAutoReconnect = _cfg.AutoReconnect;
            _settings.LoadFrom(p);
            _session.Audio.MaxBufferedMs = p.AudioMaxBufferMs;
            foreach (var it in _presetItems) it.Checked = (it.Tag as string) == p.Name;
        }
        finally { _applyingProfile = false; }
    }

    /// <summary>画面 → 一键设置：把某个内置预设（高清 / 极限低延迟）整体套用并保存；画质优先同时开帧生成+超分，速度优先两个都关。</summary>
    private void SelectPreset(string name, string label)
    {
        var p = _cfg.GetProfile(name);
        bool quality = name == "高清";
        bool lowLatency = name == "极限低延迟";
        if (quality || lowLatency) p.FsrEnabled = quality;
        _cfg.Current = p;
        ApplyProfileToControls(p);
        ApplyAllSettings();
        // 一键设置联动帧生成：画质优先开、速度优先关（其余档位不改用户自己的开关）
        if (quality || lowLatency) SetLsfgEnabled(quality, this);
        SyncMenuChecks();
        SaveSettings();
        _ = EnsureAudioMatchesSessionAsync();
        StatusOk(quality
            ? Lang.F("已应用「{0}」：帧生成和超分已打开（编码相关的重新连接后生效）", "Applied \"{0}\": frame generation and super resolution on (encoding changes apply after reconnecting)", label)
            : Lang.F("已应用「{0}」（编码相关的重新连接后生效）", "Applied \"{0}\" (encoding changes apply after reconnecting)", label));
    }

    // ---------------- 设置弹窗用的内部入口 ----------------

    internal AppConfig Config => _cfg;

    internal bool AutoFitWindowOn
    {
        get => _autoFitWindow;
        set
        {
            _autoFitWindow = value;
            _cfg.AutoFitWindow = value;
            _cfg.Save();
            if (value) FitWindowToPicture();
        }
    }

    internal bool SidePanelVisible
    {
        get => _settings.Visible;
        set
        {
            _settings.Visible = value;
            if (value)
            {
                _settings._cfgAutoReconnect = _cfg.AutoReconnect;
                _settings.LoadFrom(_cfg.Current);
            }
            else _video.Focus();
        }
    }

    internal bool HudOn
    {
        get => _cfg.Hud;
        set
        {
            _cfg.Hud = value;
            _hud.Visible = value && _connected;
            _cfg.Save();
            if (value) PlaceHud();
        }
    }

    internal int HudCorner
    {
        get => _cfg.HudCorner;
        set
        {
            _cfg.HudCorner = Math.Clamp(value, 0, 3);
            _cfg.Save();
            PlaceHud();
        }
    }

    /// <summary>掌机屏幕是否处于「已熄灭」：连接后取实际/最后一次指令状态，未连接时取默认偏好。</summary>
    internal bool DeviceScreenOff
    {
        get => _connected ? !_screenOn : _cfg.ScreenOffOnConnect;
        set => SetDeviceScreenOff(value, persist: true);
    }

    internal bool DeviceScreenOn
    {
        get => !DeviceScreenOff;
        set => DeviceScreenOff = !value;
    }

    /// <summary>
    /// 统一切换掌机屏幕亮/灭：发控制消息、同步菜单勾选；persist 时同时把这一选择记成下次连接的默认。
    /// 硬件上手动点亮屏幕不走这里（由 StartScreenPowerWatch 轮询发现后只改状态，不改默认偏好）。
    /// </summary>
    private void SetDeviceScreenOff(bool off, bool persist)
    {
        if (_connected && _switchMode)
        {
            SyncScreenMenuCheck();
            StatusBad(Lang.T("Switch 上不能遥控熄屏，请直接按 Switch 的电源键", "The Switch screen cannot be turned off remotely; use the Switch power button"));
            return;
        }
        _screenOn = !off;
        if (persist)
        {
            _cfg.ScreenOffOnConnect = off;
            _cfg.Save();
        }
        if (_connected)
        {
            _session.SetScreenPower(!off);
            Volatile.Write(ref _lastPowerCmdTick, Environment.TickCount64);
            StatusOk(off ? Lang.T("掌机屏幕已熄灭", "Device screen turned off")
                         : Lang.T("掌机屏幕已点亮", "Device screen turned on"));
        }
        else if (persist)
        {
            StatusOk(off ? Lang.T("已开启：连接后自动熄灭掌机屏幕", "On: device screen turns off on connect")
                         : Lang.T("已关闭：连接后保持掌机屏幕点亮", "Off: device screen stays on when connecting"));
        }
        SyncScreenMenuCheck();
    }

    /// <summary>画面菜单根上的「显示实时数据」：切换 HUD 并在状态栏说一声。</summary>
    private void ToggleHud()
    {
        HudOn = !HudOn;
        SyncMenuChecks();
        StatusOk(_cfg.Hud ? Lang.T("已显示实时数据", "Live stats shown")
                          : Lang.T("已隐藏实时数据", "Live stats hidden"));
    }

    internal string ScreenTarget => EffectiveScreenTarget;

    internal void SetScreenTarget(string val) => _ = SetScreenTargetAsync(val);

    internal void RotateDeviceScreen()
    {
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("Switch 不支持旋转屏幕，请直接在 Switch 上操作", "Rotating the screen is not supported on Switch; use the Switch directly"));
            return;
        }
        if (!_connected) { StatusBad(Lang.T("未连接，旋转没有生效", "Not connected; rotation was not sent")); return; }
        _session.SendSimple(ControlMsg.TypeRotateDevice);
    }

    /// <summary>从弹窗里点“进入全屏”：弹窗已关掉后回到主窗口再切。</summary>
    internal void ToggleFullscreenFromDialog() => ToggleFullscreen();

    internal void ShowStatus(string s) => StatusOk(s);

    private void SaveSettings()
    {
        if (_applyingProfile) return;
        _settings.ApplyTo(_cfg.Current);
        _cfg.WindowWidth = ClientSize.Width;
        _cfg.WindowHeight = ClientSize.Height;
        _cfg.Save();
    }

    private LinkOptions BuildOptions()
    {
        var p = _cfg.Current;
        var o = p.ToOptions();
        o.LogLevel = _cli.DebugLog ? "verbose" : "warn";
        return o;
    }

    private void ApplyAllSettings()
    {
        ApplyRenderSettings();
        ApplyAudioSettings();
        ApplyGamepadSettings();
        ApplyLsfgToSession();
    }

    // ---------------- 帧生成（LSFG 补帧，在 PC 上跑）----------------

    /// <summary>找 Lossless.dll：配置指定 > 程序目录/runtime > 开发目录 DEV\tools\lsfg。</summary>
    private string? ResolveLsfgDllPath()
    {
        var set = _cfg.LsfgDllPath;
        if (!string.IsNullOrWhiteSpace(set) && File.Exists(set)) return set;
        var local = AppPaths.FindFirst("Lossless.dll", Path.Combine("runtime", "Lossless.dll"));
        if (local != null) return local;
        return AppPaths.FindFirst(
            Path.Combine("DEV", "tools", "lsfg", "Lossless-3.2.2.dll"),
            Path.Combine("DEV", "tools", "lsfg", "Lossless.dll"));
    }

    internal bool LsfgEnabled => _cfg.LsfgEnabled;
    internal int LsfgTargetFps => _cfg.LsfgTargetFps;
    internal int LsfgGeneratedFrames => _cfg.LsfgGeneratedFrames;
    /// <summary>补帧方案："lossless"=小黄鸭（Lossless.dll）/ "builtin"=内置光流（不用小黄鸭）。</summary>
    internal string LsfgMode => _cfg.LsfgMode == "builtin" ? "builtin" : "lossless";
    /// <summary>内置补帧光流精度：4=标准，2=精细（只影响「内置」方案）。</summary>
    internal int LsfgFlowScale => _cfg.LsfgFlowScale == 2 ? 2 : 4;
    /// <summary>小黄鸭档位：true=performance（更省显卡、延迟更低），只影响「小黄鸭」方案。</summary>
    internal bool LsfgPerformance => _cfg.LsfgPerformance;

    private void ApplyLsfgToSession()
    {
        string mode = LsfgMode;
        _session.SetLsfg(_cfg.LsfgEnabled, mode == "builtin" ? null : ResolveLsfgDllPath(),
            _cfg.LsfgGeneratedFrames, _cfg.LsfgTargetFps, mode, LsfgFlowScale);
        // 档位不在 SetLsfg 参数里（避免改一处要改很多调用点），单独透传一次
        _session.SetLsfgPerformance(LsfgPerformance);
    }

    private void ToggleLsfg() => SetLsfgEnabled(!_cfg.LsfgEnabled, this);

    internal void SetLsfgEnabled(bool on, IWin32Window? owner = null)
    {
        bool wasOn = _cfg.LsfgEnabled;
        if (on && LsfgMode != "builtin")
        {
            string? dll = ResolveLsfgDllPath();
            if (dll == null)
            {
                using var dlg = new OpenFileDialog
                {
                    Title = Lang.T("选择 Lossless.dll（在 Lossless Scaling 的安装目录里）",
                                   "Select Lossless.dll (from your Lossless Scaling install)"),
                    Filter = "Lossless.dll|Lossless*.dll|DLL (*.dll)|*.dll",
                    CheckFileExists = true,
                };
                if (dlg.ShowDialog(owner ?? this) != DialogResult.OK) { SyncMenuChecks(); return; }
                dll = dlg.FileName;
            }
            _cfg.LsfgDllPath = dll;
        }
        _cfg.LsfgEnabled = on;
        _cfg.Save();
        SyncMenuChecks();
        ApplyLsfgToSession();
        if (!_connected)
            StatusOk(on ? Lang.T("帧生成已开，连接后生效", "Frame generation on; applies once connected")
                        : Lang.T("帧生成已关", "Frame generation off"));
        else
            StatusOk(on ? Lang.T($"帧生成已开（{LsfgModeText()}）", $"Frame generation on ({LsfgModeText()})")
                        : Lang.T("帧生成已关", "Frame generation off"));
        // 开启时提示一下：画面更顺但延迟会略微增加（用户要求；已经是开的状态就不重复弹）
        if (on && !wasOn)
            Notice.Show(owner ?? this,
                Lang.T(
                "帧生成已开启。\n\n开启后画面会更流畅，但延迟会稍微增加一点（约 1 帧，手感没原来跟手）；如果更在意低延迟，可以点「画面 → 帧生成」关掉。",
                "Frame generation is on.\n\nIt makes motion smoother but adds a little latency (about one frame). Turn it off from Picture → Frame generation if lowest latency matters more."),
                Lang.T("帧生成提示", "Frame generation"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private void ToggleFsr() => SetFsrEnabled(!_cfg.Current.FsrEnabled);

    /// <summary>超分辨率（FSR 1.0）开关：写配置、存盘、立即应用到当前会话，并同步菜单勾选与右侧面板。</summary>
    internal void SetFsrEnabled(bool on)
    {
        if (on == _cfg.Current.FsrEnabled) return;
        _cfg.Current.FsrEnabled = on;
        _cfg.Save();
        SyncMenuChecks();
        if (_settings.Visible) _settings.LoadFrom(_cfg.Current);
        ApplyRenderSettings();
        StatusOk(on ? Lang.T("超分辨率（FSR）已开", "Super resolution (FSR) on")
                    : Lang.T("超分辨率（FSR）已关", "Super resolution (FSR) off"));
    }

    internal void SetLsfgTargetFps(int fps)
    {
        fps = fps is 60 or 90 or 120 ? fps : 0;
        if (fps == _cfg.LsfgTargetFps) return;
        _cfg.LsfgTargetFps = fps;
        _cfg.Save();
        SyncMenuChecks();
        ApplyLsfgToSession();
        StatusOk(fps > 0 ? Lang.T($"补帧目标: {fps} 帧", $"Frame gen target: {fps} fps")
                         : Lang.T("补帧目标: 无上限（按倍率）", "Frame gen target: unlimited"));
    }

    internal void SetLsfgFrames(int generatedFrames)
    {
        generatedFrames = Math.Clamp(generatedFrames, 1, 3);
        if (generatedFrames == _cfg.LsfgGeneratedFrames) return;
        _cfg.LsfgGeneratedFrames = generatedFrames;
        _cfg.Save();
        SyncMenuChecks();
        ApplyLsfgToSession();
        StatusOk(Lang.T($"补帧倍率: {generatedFrames + 1}x", $"Frame gen multiplier: {generatedFrames + 1}x"));
    }

    internal void PickLsfgDll(IWin32Window? owner = null)
    {
        using var dlg = new OpenFileDialog
        {
            Title = Lang.T("选择 Lossless.dll（在 Lossless Scaling 的安装目录里）",
                           "Select Lossless.dll (from your Lossless Scaling install)"),
            Filter = "Lossless.dll|Lossless*.dll|DLL (*.dll)|*.dll",
            CheckFileExists = true,
        };
        if (dlg.ShowDialog(owner ?? this) != DialogResult.OK) return;
        _cfg.LsfgDllPath = dlg.FileName;
        _cfg.Save();
        // 导入 DLL 说明想用「小黄鸭」方案：如果当前是内置方案，顺手切过去
        bool switched = LsfgMode != "lossless";
        if (switched)
        {
            _cfg.LsfgMode = "lossless";
            _cfg.Save();
        }
        SyncMenuChecks();
        ApplyLsfgToSession();
        StatusOk(switched
            ? Lang.T("已导入 Lossless.dll，补帧方案已切到小黄鸭", "Lossless.dll imported; engine switched to Lossless Scaling")
            : Lang.T("已导入 Lossless.dll", "Lossless.dll imported"));
    }

    /// <summary>切换补帧方案：小黄鸭（执行 Lossless.dll）与内置光流补帧（不用 DLL）。</summary>
    internal void SetLsfgMode(string mode)
    {
        mode = mode == "builtin" ? "builtin" : "lossless";
        if (mode == LsfgMode) return;
        _cfg.LsfgMode = mode;
        _cfg.Save();
        SyncMenuChecks();
        ApplyLsfgToSession();
        StatusOk(mode == "builtin"
            ? Lang.T("补帧方案: 内置（不用小黄鸭）", "Frame gen engine: built-in (no Lossless.dll)")
            : Lang.T("补帧方案: 小黄鸭（Lossless.dll）", "Frame gen engine: Lossless Scaling (Lossless.dll)"));
    }

    /// <summary>当前补帧模式：目标帧率优先，无目标时按倍率。</summary>
    private string LsfgModeText() => _cfg.LsfgTargetFps > 0
        ? Lang.T($"目标 {_cfg.LsfgTargetFps} 帧", $"target {_cfg.LsfgTargetFps} fps")
        : Lang.T($"{_cfg.LsfgGeneratedFrames + 1}x", $"{_cfg.LsfgGeneratedFrames + 1}x");

    /// <summary>切换内置补帧的光流精度（4=标准 / 2=精细）：精细档马赛克更细但更吃显卡。</summary>
    internal void SetLsfgFlowScale(int scale)
    {
        scale = scale == 2 ? 2 : 4;
        if (scale == LsfgFlowScale) return;
        _cfg.LsfgFlowScale = scale;
        _cfg.Save();
        ApplyLsfgToSession();
        StatusOk(scale == 2
            ? Lang.T("光流精度: 精细（更细腻，更吃显卡）", "Flow precision: fine (sharper, costs more GPU)")
            : Lang.T("光流精度: 标准（更省显卡）", "Flow precision: standard (lighter on the GPU)"));
    }

    /// <summary>切换小黄鸭补帧档位（画质 / 性能）：性能档更省显卡也更跟手，仅对小黄鸭方案有效。</summary>
    internal void SetLsfgPerformance(bool performance)
    {
        if (performance == _cfg.LsfgPerformance) return;
        _cfg.LsfgPerformance = performance;
        _cfg.Save();
        _session.SetLsfgPerformance(performance);
        StatusOk(performance
            ? Lang.T("小黄鸭档位: 性能（更省显卡、延迟更低）", "Lossless tier: performance (lighter, lower latency)")
            : Lang.T("小黄鸭档位: 画质（运动更稳）", "Lossless tier: quality (steadier motion)"));
    }

    /// <summary>帧生成当前到底用没用上（给设置弹窗显示）：选的是哪个方案、能否用、是否真的在跑。</summary>
    internal (string Text, System.Drawing.Color Color) LsfgStatus()
    {
        if (!_cfg.LsfgEnabled)
            return (Lang.T("未开启", "Off"), Theme.TextDim);
        bool builtin = LsfgMode == "builtin";
        string mode = LsfgModeText();
        string file;
        if (builtin)
        {
            file = _cfg.LsfgFlowScale == 2
                ? Lang.T("内置光流补帧（精细）", "built-in optical-flow frame gen (fine)")
                : Lang.T("内置光流补帧", "built-in optical-flow frame gen");
        }
        else
        {
            string? dll = ResolveLsfgDllPath();
            if (dll == null)
                return (Lang.T("已勾选，但找不到 Lossless.dll（小黄鸭）：点下面「选择…」或方案改用「内置」",
                                "On, but Lossless.dll (Lossless Scaling) not found: use Browse… below or switch the engine to Built-in"),
                        System.Drawing.Color.FromArgb(235, 175, 80));
            file = Path.GetFileName(dll) + (LsfgPerformance
                ? Lang.T("（性能档）", " (perf)")
                : Lang.T("（画质档）", " (quality)"));
        }
        if (_connected)
        {
            if (_session.LsfgActive)
                return (Lang.T($"正在使用 {file} · {mode}", $"Running with {file} · {mode}"),
                        System.Drawing.Color.FromArgb(120, 215, 140));
            string? err = _session.LsfgError;
            if (!string.IsNullOrEmpty(err))
                return (Lang.T($"已开启，但补帧没起来：{err}", $"On, but failed: {err}"),
                        System.Drawing.Color.FromArgb(235, 110, 110));
            return (Lang.T($"已开启，正在准备 {file} · {mode}…", $"Starting with {file} · {mode}…"), Theme.TextDim);
        }
        return (Lang.T($"已开启（连接后生效）· 将使用 {file} · {mode}",
                        $"On (applies when connected) · will use {file} · {mode}"), Theme.TextDim);
    }

    /// <summary>把 PC 手柄直通和键盘当手柄（含布局与键位表）同步到当前会话；没连接时只记设置。</summary>
    private void ApplyGamepadSettings()
    {
        _session.EnableGamepad(_cfg.Current.GamepadEnabled);
        _session.SetKeyGamepad(_cfg.KeyGamepadEnabled, _cfg.GamepadLayout, KeyGamepadConfig.Resolve(_cfg));
    }

    internal void ShowKeySettingsDialog(IWin32Window? owner = null)
    {
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("Switch 不支持电脑键盘当手柄，请直接用 Switch 手柄玩",
                             "PC keyboard as gamepad is not supported on Switch; use the Switch controllers"));
            return;
        }
        _session.ReleaseGamepadKeys();
        using var dlg = new KeyGamepadDialog(_cfg, () =>
        {
            _cfg.Save();
            _session.ReleaseGamepadKeys();
            ApplyGamepadSettings();
        });
        dlg.ShowDialog(owner ?? this);
        _session.ReleaseGamepadKeys();
        _video.Focus();
    }

    internal void ShowDeviceResolutionDialog(IWin32Window? owner = null)
    {
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("Switch 的画面由 SysDVR 固定输出 1280×720，不能调分辨率",
                             "The Switch picture is fixed at 1280×720 by SysDVR; resolution cannot be changed"));
            Notice.Show(owner ?? this,
                Lang.T("Switch 的画面由 SysDVR 固定输出 1280×720，不用调。", "The Switch picture is fixed at 1280×720 by SysDVR; nothing to adjust."),
                Lang.T("掌机输出分辨率", "Device output resolution"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        string? serial = _selectedDevice?.Serial;
        if (string.IsNullOrEmpty(serial)) serial = _session.Client.Serial;
        if (string.IsNullOrEmpty(serial))
        {
            try { serial = _adb.ListDevices().FirstOrDefault(d => d.State == "device")?.Serial; } catch { }
        }
        if (string.IsNullOrEmpty(serial))
        {
            Notice.Show(owner ?? this,
                Lang.T("改分辨率改的是掌机本身，得先连上掌机。\n\n插好数据线，点「连接 → 有线连接」上来后再试。",
                       "Resolution is a device setting, so the device must be connected first.\n\nPlug in the USB cable, then use Connect → USB to connect."),
                Lang.T("掌机输出分辨率", "Device output resolution"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new DeviceResolutionDialog(_adb, _cfg, serial);
        dlg.ShowDialog(owner ?? this);
        _video.Focus();
    }

    private void ApplyRenderSettings()
    {
        var p = _cfg.Current;
        _session.RendererSettings(p.VSync ? false : true, p.ScaleMode, p.ColorMode, p.Brightness, p.Contrast, p.Saturation);
        _session.SetSharpen(p.Sharpen);
        _session.SetUpscale(p.FsrEnabled);
        _session.SetFsrSharpness(p.FsrSharpness);
        _session.SetTearing(p.AllowTearing);
    }

    private void ApplyAudioSettings()
    {
        var p = _cfg.Current;
        _session.Audio.MaxBufferedMs = p.AudioMaxBufferMs;
        _session.SetAudioSettings(p.AudioEnabled, p.AudioLatencyMs, p.AudioDelayMs, p.Volume);
    }

    private bool _switchingAudio;

    /// <summary>正在跑的会话，声音开关是否和设置一致。</summary>
    private bool SessionAudioMatches => _session.Options.AudioEnabled == _cfg.Current.AudioEnabled;

    /// <summary>
    /// 声音开关是设备端服务的启动参数（audio=true 才会采集声音，output=REMOTE_SUBMIX 会把声音从掌机
    /// 转走送到电脑；audio=false 时声音留在掌机）。协议里没有“中途开关音频流”的控制消息，所以已连接时
    /// 改这一项必须带着新参数重开会话——以前只改本地 Audio.Enabled，设备端根本没在送声音，
    /// 表现为勾了“使用设备声音”没用、PC 不响、声音还在掌机（用户实测踩到）。
    /// </summary>
    private async Task SwitchAudioAsync(bool on)
    {
        if (_switchingAudio || !_connected) return;
        _switchingAudio = true;
        _miAudio.Enabled = false;
        try
        {
            Disconnect();     // 注意：Disconnect 会画“已断开”提示；紧接着的 BeginBusy 会盖掉它
            BeginBusy(Lang.T("正在切换声音…", "Switching audio…"),
                on ? Lang.T("正在把掌机声音接到电脑…", "Routing device audio to the PC…")
                   : Lang.T("正在把声音还给掌机…", "Returning audio to the device…"),
                _switchMode
                    ? Lang.T("需要重新连接 Switch 一次，画面会闪一下（约 2~4 秒）", "Reconnects to the Switch once; the picture blinks briefly (about 2-4 seconds)")
                    : Lang.T("需要重新连接一次，画面会闪一下（约 2~4 秒）", "Reconnects once; the picture blinks briefly (about 2-4 seconds)"),
                _switchMode
                    ? new[] { Lang.T("连接 Switch", "Connecting to Switch"), Lang.T("打开画面", "Opening the video stream") }
                    : new[] { Lang.T("重新启动投屏服务", "Restarting the streaming service"), Lang.T("打开画面", "Opening the video stream") }, 0);
            if (_switchMode && !string.IsNullOrEmpty(_switchHost))
                await ConnectSwitchAsync(_switchHost!, _switchSerial, _switchVersion);
            else
                await ConnectAsync();
            if (_connected)
            {
                EndBusy();
                StatusOk(on ? Lang.T("已把掌机声音接到电脑", "Device audio is now playing on the PC")
                            : Lang.T("已把声音还给掌机（电脑静音）", "Audio is back on the device (PC silent)"));
            }
            else
            {
                EndBusy();
                ShowIdleHint();
            }
        }
        finally
        {
            _switchingAudio = false;
            _miAudio.Enabled = true;
        }
    }

    /// <summary>设置面板/弹窗/预设改了“打开声音”后调用：和当前会话不一致就自动重开一次，保证立即生效。</summary>
    private async Task EnsureAudioMatchesSessionAsync()
    {
        if (!_connected || SessionAudioMatches) return;
        _miAudio.Checked = _cfg.Current.AudioEnabled;
        await SwitchAudioAsync(_cfg.Current.AudioEnabled);
    }

    // ---------------- 投屏屏幕（折叠屏 / 翻盖机的内外屏跟随） ----------------

    private bool _switchingScreen;
    private CancellationTokenSource? _screenWatchCts;
    private CancellationTokenSource? _screenPowerWatchCts;
    private long _lastPowerCmdTick;
    /// <summary>本次启动的命令行屏幕覆盖（--screen），用户在菜单里改过就作废。</summary>
    private string? _screenCliOverride;

    /// <summary>当前生效的投屏屏幕目标："auto" 或固定 display id；命令行 --screen 只本次生效。</summary>
    private string EffectiveScreenTarget =>
        string.IsNullOrWhiteSpace(_screenCliOverride) ? _cfg.ScreenTarget : _screenCliOverride!;

    /// <summary>根据设置算出会话要用的 display id：固定值要先确认设备上真有这块屏，否则回退到当前亮屏的那块。</summary>
    private int ResolveDisplayId(string? serial)
    {
        string t = EffectiveScreenTarget;
        if (!string.Equals(t, "auto", StringComparison.OrdinalIgnoreCase) && int.TryParse(t, out int fixedId))
        {
            try
            {
                var list = _adb.ListDisplays(serial);
                if (list.Count == 0 || list.Any(d => d.Id == fixedId && d.Usable)) return fixedId;
                Logger.W($"指定的屏幕 #{fixedId} 在这台设备上不存在，改用当前亮屏的那块");
            }
            catch (Exception e) { Logger.W("读屏幕列表失败: " + e.Message); }
        }
        try { return _adb.ActiveDisplayId(serial); }
        catch (Exception e) { Logger.W("探测亮屏失败，退回主屏: " + e.Message); return 0; }
    }

    private async Task SetScreenTargetAsync(string val)
    {
        _screenCliOverride = null;
        _cfg.ScreenTarget = val;
        _cfg.Save();
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("Switch 只有一块屏幕，投屏屏幕设置对它不生效", "The Switch has a single screen; the mirrored-screen setting does not apply"));
            return;
        }
        if (!_connected)
        {
            StatusOk(val == "auto"
                ? Lang.T("投屏屏幕已设为自动（哪块屏亮就投哪块），下次连接生效", "Mirrored screen set to Auto; applies on next connection")
                : Lang.T("已将投屏屏幕保存，下次连接生效", "Mirrored screen saved; applies on next connection"));
            return;
        }
        string? serial = _session.Client.Serial ?? _selectedDevice?.Serial;
        int want = await Task.Run(() => ResolveDisplayId(serial));
        if (_session.Options.DisplayId == want)
        {
            StatusInfo(want == 0 ? Lang.T("现在投的就是主屏幕", "Already mirroring the main screen")
                                 : Lang.F("现在投的就是副屏幕（display {0}）", "Already mirroring display {0}", want));
            return;
        }
        await SwitchScreenAsync();
    }

    /// <summary>
    /// 投哪块屏是设备端服务的启动参数（display_id），中途改不了，只能带着新参数重开会话。
    /// 和 SwitchAudioAsync 同一套路：断开 → 转圈提示 → 用同一设备重连。
    /// </summary>
    private async Task SwitchScreenAsync()
    {
        if (_switchingScreen || !_connected || _switchMode) return;
        _switchingScreen = true;
        try
        {
            Disconnect();
            BeginBusy(Lang.T("正在切换屏幕…", "Switching screen…"),
                Lang.T("正在切到另一块屏幕…", "Switching to the other screen…"),
                Lang.T("需要重新连接一次，画面会闪一下（约 2~4 秒）", "Reconnects once; the picture blinks briefly (about 2-4 seconds)"),
                new[] { Lang.T("重新启动投屏服务", "Restarting the streaming service"), Lang.T("打开画面", "Opening the video stream") }, 0);
            await ConnectAsync();
            if (_connected)
            {
                EndBusy();
                int did = _session.Options.DisplayId;
                StatusOk(did == 0 ? Lang.T("已切到主屏幕", "Now mirroring the main screen")
                                   : Lang.F("已切到副屏幕（display {0}）", "Now mirroring display {0}", did));
            }
            else
            {
                EndBusy();
                ShowIdleHint();
            }
        }
        finally { _switchingScreen = false; }
    }

    /// <summary>
    /// 自动跟随亮屏：只有多块内建屏的设备（折叠屏/翻盖机）才开轮询，普通手机零开销。
    /// 每 1.5 秒查一次哪块内建屏亮着；翻盖瞬间屏幕状态会抖动，隔 0.7 秒再确认一次才切换会话。
    /// </summary>
    private void StartScreenWatch(string serial)
    {
        StopScreenWatch();
        if (!string.Equals(EffectiveScreenTarget, "auto", StringComparison.OrdinalIgnoreCase)) return;
        var cts = new CancellationTokenSource();
        _screenWatchCts = cts;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            bool multi = false;
            try { multi = _adb.HasMultipleInternalDisplays(serial); } catch { }
            if (!multi) return;
            Logger.I("检测到多块内建屏幕：已开启「自动跟随亮屏」");
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(1500, ct); } catch { break; }
                if (!_connected || _switchingScreen) continue;
                if (!string.Equals(EffectiveScreenTarget, "auto", StringComparison.OrdinalIgnoreCase)) continue;
                int active;
                try { active = _adb.ActiveDisplayId(serial); } catch { continue; }
                int cur = _session.Options.DisplayId;
                if (active == cur) continue;
                // 翻盖过程里屏幕状态会短暂抖动，等一拍再确认
                try { await Task.Delay(700, ct); } catch { break; }
                if (!_connected || _switchingScreen) continue;
                if (!string.Equals(EffectiveScreenTarget, "auto", StringComparison.OrdinalIgnoreCase)) continue;
                int again;
                try { again = _adb.ActiveDisplayId(serial); } catch { continue; }
                if (again != active || again == _session.Options.DisplayId) continue;
                Logger.I($"亮屏变化: display {cur} -> {again}，自动跟随切换");
                if (IsDisposed) break;
                try { BeginInvoke(() => _ = SwitchScreenAsync()); } catch { break; }
            }
        }, ct);
    }

    private void StopScreenWatch()
    {
        try { _screenWatchCts?.Cancel(); } catch { }
        _screenWatchCts?.Dispose();
        _screenWatchCts = null;
    }

    /// <summary>
    /// 轮询掌机物理屏幕到底亮没亮：scrcpy 熄屏后 dumpsys display 的 state 仍是 ON，
    /// 真正的开关在 SurfaceFlinger 的 powerMode（SurfaceControl.setDisplayPowerMode 改的就是它）。
    /// 用户手动按电源键点亮屏幕时，这里发现实际状态和本地记录不一致，就同步 _screenOn 和菜单勾选，
    /// 不覆盖默认偏好；这样再点一次「熄灭掌机屏幕」就能立刻生效（以前要开关两次）。
    /// </summary>
    private void StartScreenPowerWatch(string serial)
    {
        StopScreenPowerWatch();
        var cts = new CancellationTokenSource();
        _screenPowerWatchCts = cts;
        var ct = cts.Token;
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                try { await Task.Delay(1200, ct).ConfigureAwait(false); } catch { break; }
                if (!_connected) continue;
                // 刚发过熄屏/亮屏指令时 SurfaceFlinger 需要一点时间生效，宽限期内不判
                if (Environment.TickCount64 - Volatile.Read(ref _lastPowerCmdTick) < 1800) continue;
                int displayId = 0;
                try { displayId = _session.Options.DisplayId; } catch { }
                bool? actual;
                try { actual = _adb.ScreenPowerOn(serial, displayId); } catch { continue; }
                if (actual is not bool on || on == _screenOn) continue;
                // 二次确认，避免面板过渡瞬间误判
                try { await Task.Delay(400, ct).ConfigureAwait(false); } catch { break; }
                if (!_connected) continue;
                if (Environment.TickCount64 - Volatile.Read(ref _lastPowerCmdTick) < 1800) continue;
                bool? again;
                try { again = _adb.ScreenPowerOn(serial, displayId); } catch { continue; }
                if (again != on || on == _screenOn) continue;
                Logger.I($"掌机屏幕实际状态变化: {(_screenOn ? "亮" : "灭")} -> {(on ? "亮" : "灭")}");
                if (IsDisposed) break;
                try
                {
                    BeginInvoke(() =>
                    {
                        if (!_connected || _screenOn == on) return;
                        _screenOn = on;
                        SyncScreenMenuCheck();
                        StatusInfo(on ? Lang.T("掌机屏幕已点亮", "Device screen is on")
                                      : Lang.T("掌机屏幕已熄灭", "Device screen is off"));
                    });
                }
                catch { break; }
            }
        }, ct);
    }

    private void StopScreenPowerWatch()
    {
        try { _screenPowerWatchCts?.Cancel(); } catch { }
        _screenPowerWatchCts?.Dispose();
        _screenPowerWatchCts = null;
    }

    /// <summary>底部状态栏左侧文字的语义样式：普通 / 信息（蓝） / 成功（绿） / 警告或不支持（红）。</summary>
    private enum StatusKind { Normal, Info, Ok, Bad }

    /// <summary>
    /// 底部状态栏左侧文字。有提示含义的用加粗 + 颜色区分：蓝 = 进度/一般说明，绿 = 成功/已应用，红 = 警告/不支持/失败。
    /// </summary>
    private void Status(string s, StatusKind kind = StatusKind.Normal)
    {
        if (IsDisposed) return;
        _stMain.Text = s;
        _stMain.Font = kind == StatusKind.Normal ? _stMainFont : _stMainBoldFont;
        _stMain.ForeColor = kind switch
        {
            StatusKind.Bad => Theme.Bad,
            StatusKind.Ok => Theme.Value,
            StatusKind.Info => Theme.Accent,
            _ => Theme.Text,
        };
    }

    private void StatusOk(string s) => Status(s, StatusKind.Ok);
    private void StatusInfo(string s) => Status(s, StatusKind.Info);
    private void StatusBad(string s) => Status(s, StatusKind.Bad);

    /// <summary>在画面区显示“现在没连上、下一步点哪”，不能只留一张黑屏让人猜。</summary>
    private void SetScreenHint(string title, string lines, params VideoPanel.HintButton[] buttons)
    {
        if (_video == null) return;
        _video.ClearBusy();
        _video.HideSurface();   // 显示提示前先隐藏视频子窗口，父面板 GDI 提示才能露出来
        _video.ShowHint = true;
        _video.HintTitle = title;
        _video.HintLines = lines;
        _video.HintButtons = buttons;
        _video.Invalidate();
    }

    /// <summary>未连接引导页上的直达连接按钮：和「连接」菜单里的三个入口完全一样。</summary>
    private VideoPanel.HintButton[] ConnectHintButtons(bool switchFirst = false)
    {
        var usb = new VideoPanel.HintButton(Lang.T("有线连接", "Connect via USB"), () => _ = ConnectWiredAsync());
        var wifi = new VideoPanel.HintButton(Lang.T("无线连接", "Connect over Wi-Fi"), () => _ = WirelessMenuClickAsync());
        var sw = new VideoPanel.HintButton(Lang.T("连接 Switch", "Connect Switch"), () => _ = ConnectSwitchInteractiveAsync());
        if (switchFirst) return new[] { sw with { Primary = true }, usb, wifi };
        return new[] { usb with { Primary = true }, wifi, sw };
    }

    private void ClearScreenHint()
    {
        if (_video == null) return;
        // 不重绘、不擦黑：屏幕上的最后一帧提示留着，等 D3D 第一帧直接盖上去
        _video.ShowSurface();
        _video.ClearBusyForVideo();
    }

    /// <summary>没连上的引导页（断开/连接失败后回到这个）：说明 + 可直接点的连接按钮。</summary>
    private void ShowIdleHint()
    {
        SetScreenHint(Lang.T("还没有连接掌机", "Not connected yet"),
            Lang.T("插好数据线，点下面按钮就能直接开始。\nSwitch 请点「连接 Switch」，里面有设置向导。",
                   "Plug in the USB cable, then click a button below to start.\nFor a Switch, click \"Connect Switch\" — it has a setup guide."),
            ConnectHintButtons());
    }

    /// <summary>画面区显示正在处理：旋转圈 + 标题 + 当前步骤 + 进度条 + 可选步骤清单/备注 + 已等待秒数。</summary>
    private void BeginBusy(string title, string step, string note = "", string[]? steps = null, int stepIndex = -1,
                           double progress = -1)
    {
        if (IsDisposed) return;
        _video.SetBusy(title, step, note, steps, stepIndex, progress);
        StatusInfo(step);
    }

    /// <summary>只更新当前步骤（不重置已等待时间）。</summary>
    private void BusyStep(string step, int? stepIndex = null, string? note = null, string? title = null, string[]? steps = null,
                          double? progress = null)
    {
        if (IsDisposed) return;
        _video.UpdateBusy(step, stepIndex, note, title, steps, progress);
        StatusInfo(step);
    }

    private void EndBusy()
    {
        if (!IsDisposed) _video.ClearBusy();
    }

    /// <summary>
    /// 断开不能“一点就断”：先把当前连的是什么设备、走的哪条路告诉用户，让他确认。
    /// </summary>
    private void ConfirmDisconnect()
    {
        if (!_connected) { Notice.Info(this, Lang.T("断开连接", "Disconnect"), Lang.T("现在本来就没连着，不用断开。", "Nothing is connected right now.")); return; }

        if (_switchMode)
        {
            string swRes = _session.FrameWidth > 0 ? $"{_session.FrameWidth}×{_session.FrameHeight}" : "—";
            var swAns = Notice.Show(this, Lang.T("断开当前连接", "Disconnect"),
                Lang.T("当前连接：\n\n", "Current connection:\n\n") +
                Lang.T("・设备：", "- Device: ") + Lang.T("Nintendo Switch（SysDVR）", "Nintendo Switch (SysDVR)") +
                (string.IsNullOrEmpty(_switchHost) ? "" : $"（{_switchHost}）") + "\n" +
                Lang.T("・方式：", "- Link: ") + Lang.T("网络（SysDVR）", "Network (SysDVR)") + "\n" +
                Lang.T("・画面：", "- Video: ") + swRes + "\n\n" +
                Lang.T("断开后画面会停止，不影响 Switch 本身。\n想再看随时点「连接 → 连接 Switch」。",
                       "The picture stops; the Switch is not affected.\nTo resume, choose Connect → Connect Switch."),
                new NoticeButton(Lang.T("先不断", "Stay connected"), DialogResult.Cancel),
                new NoticeButton(Lang.T("断开连接", "Disconnect"), DialogResult.Yes, true));
            if (swAns == DialogResult.Yes) Disconnect();
            return;
        }

        var dev = _selectedDevice;
        string way = dev != null && !dev.IsUsb ? Lang.T("无线（Wi-Fi）", "Wi-Fi") : Lang.T("数据线（USB）", "USB cable");
        string res = _session.Client.FrameWidth > 0 ? $"{_session.Client.FrameWidth}×{_session.Client.FrameHeight}" : "—";
        var answer = Notice.Show(this, Lang.T("断开当前连接", "Disconnect"),
            Lang.T("当前连接：\n\n", "Current connection:\n\n") +
            Lang.T("・设备：", "- Device: ") + (dev?.Model ?? Lang.T("未知设备", "Unknown device")) + "\n" +
            Lang.T("・方式：", "- Link: ") + way + "\n" +
            Lang.T("・画面：", "- Video: ") + res + "\n\n" +
            Lang.T("断开后画面会停止，不影响掌机本身。\n想再看随时点「连接 → 有线连接」或「连接 → 无线连接」。",
                   "The picture stops; the device is not affected.\nTo resume, choose Connect → Connect via USB or Connect over Wi-Fi."),
            new NoticeButton(Lang.T("先不断", "Stay connected"), DialogResult.Cancel),
            new NoticeButton(Lang.T("断开连接", "Disconnect"), DialogResult.Yes, true));
        if (answer == DialogResult.Yes) Disconnect();
    }

    // ---------------- 设备 ----------------

    private void RefreshDevices()
    {
        try
        {
            _adb.EnsureServer();
            ApplyDeviceList(_adb.ListDevices().Where(d => d.State == "device").ToList());
        }
        catch (Exception e)
        {
            StatusBad(Lang.F("adb 不可用：{0}", "adb unavailable: {0}", e.Message));
            Logger.E("刷新设备失败", e);
        }
    }

    private bool _refreshingDevices;

    /// <summary>打开「连接」菜单时自己去问一遍设备，不卡界面，也不占一个菜单项。</summary>
    private void RefreshDevicesMenuAsync()
    {
        if (_refreshingDevices) return;
        _refreshingDevices = true;
        Task.Run(() =>
        {
            try { return _adb.ListDevices().Where(d => d.State == "device").ToList(); }
            catch (Exception e) { Logger.W("菜单刷新设备失败: " + e.Message); return new List<AdbDevice>(); }
        }).ContinueWith(t =>
        {
            _refreshingDevices = false;
            if (IsDisposed) return;
            try { BeginInvoke(() => ApplyDeviceList(t.Result)); } catch { }
        }, TaskScheduler.Default);
    }

    private void ApplyDeviceList(List<AdbDevice> list)
    {
        _miDevices.DropDownItems.Clear();
        _deviceItems.Clear();

        foreach (var d in list)
        {
            var dev = d;
            string kind = d.IsUsb ? Lang.T("数据线", "USB") : Lang.T("无线", "Wi-Fi");
            var it = new ToolStripMenuItem(Lang.F("{0}（{1}）", "{0} ({1})", d.Model, kind)) { ForeColor = Theme.Text };
            it.Click += (_, _) =>
            {
                _selectedDevice = dev;
                foreach (var x in _deviceItems) x.Checked = ReferenceEquals(x, it);
                StatusInfo(Lang.F("已选择 {0}", "Selected {0}", dev.Model));
            };
            _deviceItems.Add(it);
            _miDevices.DropDownItems.Add(it);
        }

        // 只有一台（或没设备）时“换一台”毫无意义，直接藏掉，菜单更短
        _miDevices.Visible = list.Count > 1;

        if (list.Count == 0)
        {
            if (!_connected) StatusBad(Lang.T("没有检测到已授权的掌机（可点「连接 → 快捷检查」）", "No authorized device found (try Connect → Quick check)"));
            if (!_connected) _selectedDevice = null;
            return;
        }

        string? want = _cli.Device ?? _cfg.LastDeviceSerial;
        var pick = list.FirstOrDefault(x => x.Serial == want) ?? (_selectedDevice != null && list.Any(x => x.Serial == _selectedDevice.Serial) ? _selectedDevice : list[0]);
        _selectedDevice = pick;
        for (int i = 0; i < list.Count && i < _deviceItems.Count; i++)
            _deviceItems[i].Checked = list[i].Serial == pick.Serial;
        if (!_connected) StatusInfo(Lang.F("发现 {0} 台掌机，已选 {1}", "Found {0} device(s), selected {1}", list.Count, pick.Model));
    }

    internal async Task ConnectOverNetworkAsync()
    {
        // IP 和端口分开填（以前一个框“IP[:端口]”，用户会把冒号写错位置）
        string initIp = _cfg.WifiIp ?? Environment.GetEnvironmentVariable("MUMULINK_DEVICE_IP") ?? "";
        int initPort = _cfg.WifiPort > 0 ? _cfg.WifiPort : 5555;
        if (!WifiPrompt.Show(this, initIp, initPort, out string ip, out int port)) return;

        _cfg.WifiIp = ip;
        _cfg.WifiPort = port;
        _cfg.Save();

        // 当前若是数据线会话，必须先断：否则会和无线争同一台设备，拔线就掉
        if (_connected) Disconnect();
        string[] steps = { Lang.T("连接掌机", "Connecting to device"), Lang.T("打开画面", "Opening the video stream") };
        BeginBusy(Lang.T("正在用无线连接…", "Connecting over Wi-Fi…"),
            Lang.F("正在连接 {0}:{1}…", "Connecting to {0}:{1}…", ip, port), "", steps, 0);
        bool ok = false;
        await Task.Run(() => ok = _adb.Connect($"{ip}:{port}"));
        if (!ok)
        {
            EndBusy();
            ShowIdleHint();
            Notice.Show(this,
                Lang.F("连不上 {0}:{1}。\n\n常见原因：\n" +
                "1) 掌机和电脑不在同一个 Wi-Fi（最常见，比如一个连了手机热点）；\n" +
                "2) 掌机没开「无线调试」，或端口不对（无线调试的端口每次重连会变）；\n" +
                "3) 路由器开了「客户端隔离」，不让设备互访；\n" +
                "4) 掌机重启过，之前的无线监听已失效。\n\n" +
                "最快的办法：插上数据线，点「连接 → 无线连接」。",
                "Cannot connect to {0}:{1}.\n\nCommon causes:\n" +
                "1) Device and PC are not on the same Wi-Fi (e.g. one is on a phone hotspot);\n" +
                "2) Wireless debugging is off, or the port is wrong (it changes after each reconnect);\n" +
                "3) The router has \"client isolation\" enabled;\n" +
                "4) The device restarted, so the wireless listener is gone.\n\n" +
                "Fastest fix: plug in the USB cable and choose Connect → Connect over Wi-Fi.", ip, port),
                Lang.T("无线连接", "Wi-Fi connection"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        RefreshDevices();
        var dev = _adb.ListDevices().FirstOrDefault(x => x.State == "device" && x.Serial.StartsWith(ip));
        if (dev == null)
        {
            EndBusy();
            ShowIdleHint();
            StatusBad(Lang.T("无线已连上，但没找到设备，请再试一次", "Wi-Fi connected but device not found; please try again"));
            return;
        }
        _selectedDevice = dev;
        BusyStep(Lang.T("正在打开画面…", "Opening the video stream…"), 1);
        await ConnectAsync();
    }

    // ---------------- 无线（mDNS 发现 + 经典 TCP 模式）----------------

    private const int WirelessPort = 5555;

    /// <summary>
    /// 一个按钮包办所有情况，用户不需要知道“开通/搜索/手输”这些概念：
    /// ① 以前开过无线 → 直接拿记下的地址试；② 不行就插线一键开通；③ 再不行才 mDNS 搜；
    /// ④ 全不行只说一句“请插一下线再点”。
    /// </summary>
    private async Task WirelessOneShotAsync()
    {
        if (_connected && _switchMode)
        {
            StatusBad(Lang.T("当前连着 Switch（SysDVR）：无线连接是安卓掌机的功能；要连掌机请先点「连接 → 断开连接」",
                             "Connected to a Switch (SysDVR): Connect over Wi-Fi is for Android devices; choose Connect → Disconnect first"));
            return;
        }
        if (_connected && Notice.Show(this,
                Lang.T("改成无线会先断开当前画面，几秒钟后自动重连。继续？", "Switching to Wi-Fi disconnects the current stream and reconnects in a few seconds. Continue?"),
                Lang.T("使用无线", "Use Wi-Fi"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        // 当前画面若走在数据线上必须先断开：否则后面的 ConnectAsync 会直接返回“已连接”，
        // 界面提示“可以拔线了”，但会话其实还绑在 USB 上——一拔线就掉（用户实测踩到）。
        if (_connected) Disconnect();

        string[] stepsReconnect =
        {
            Lang.T("连接掌机", "Connecting to device"),
            Lang.T("打开画面", "Opening the video stream"),
        };
        string[] stepsEnable =
        {
            Lang.T("把掌机切成无线模式", "Enabling wireless mode on the device"),
            Lang.T("找到掌机地址", "Finding the device address"),
            Lang.T("连接掌机", "Connecting to device"),
            Lang.T("打开画面", "Opening the video stream"),
        };
        string[] stepsSearch =
        {
            Lang.T("搜索局域网掌机", "Searching the local network"),
            Lang.T("连接掌机", "Connecting to device"),
            Lang.T("打开画面", "Opening the video stream"),
        };

        // ① 试过这个地址，先直接重连（掌机没重启的话 tcpip 还在监听，根本不用插线）
        if (!string.IsNullOrEmpty(_cfg.WifiIp))
        {
            int lastPort = _cfg.WifiPort > 0 ? _cfg.WifiPort : WirelessPort;
            BeginBusy(Lang.T("正在用无线连接…", "Connecting over Wi-Fi…"),
                Lang.F("正在连接上次的地址 {0}:{1}…", "Connecting to the last address {0}:{1}…", _cfg.WifiIp, lastPort),
                Lang.T("不用插线；如果掌机重启过，这一步连不上会自动改走插线开通。",
                       "No cable needed. If the device restarted, this falls back to enabling via cable automatically."),
                stepsReconnect, 0);
            if (await TryWirelessAsync(_cfg.WifiIp!, lastPort, connectStep: 0, openStep: 1)) return;
            Logger.I("上次的无线地址连不上，继续试插线开通");
        }

        // ② 插着线：开通 TCP 模式后自动拿到地址并连上
        BeginBusy(Lang.T("正在切换到无线…", "Switching to Wi-Fi…"),
            Lang.T("正在检查数据线…", "Checking for a USB connection…"),
            Lang.T("需要插着数据线开通一次，之后就能拔线", "The USB cable is needed once to enable wireless; unplug afterwards"),
            stepsEnable, 0);

        AdbDevice? usb = null;
        await Task.Run(() => usb = _adb.ListDevices().FirstOrDefault(d => d.State == "device" && d.IsUsb));
        if (usb != null)
        {
            BusyStep(Lang.T("正在把掌机切成无线模式…", "Switching the device to wireless mode…"), 0,
                     note: Lang.T("掌机重启无线服务大约要 3~5 秒，请稍等", "Restarting the wireless service takes about 3-5 seconds"));
            var r = await Task.Run(() => _adb.TcpMode(usb.Serial, WirelessPort));
            if (r.Ok)
            {
                BusyStep(Lang.T("等待掌机无线服务启动…", "Waiting for the wireless service to start…"), 1);
                await Task.Delay(2500);      // adbd 重启要时间
                BusyStep(Lang.T("正在读取掌机的 Wi-Fi 地址…", "Reading the device's Wi-Fi address…"), 1);
                string? ip = await Task.Run(() => _adb.WifiIp(usb.Serial));
                if (!string.IsNullOrEmpty(ip) &&
                    await TryWirelessAsync(ip!, WirelessPort, connectStep: 2, openStep: 3)) return;
            }
            else
            {
                Logger.W("tcpip 失败：" + (r.StdOut + r.StdErr).Trim());
            }
        }

        // ③ 没能开通，至少看一眼局域网上有没有在广播的设备（开了“无线调试”的机器会出现在这里）
        BusyStep(Lang.T("正在搜索局域网里的掌机…", "Searching for devices on the local network…"), 0,
                 title: Lang.T("正在搜索无线掌机…", "Looking for wireless devices…"), steps: stepsSearch);
        var svc = await Task.Run(() => _adb.MdnsServices());
        if (svc.Count > 0)
        {
            var pick = svc.Count == 1 ? svc[0] : ServicePrompt.Show(this, svc);
            if (pick != null && await TryWirelessAsync(pick.Host, pick.Port, connectStep: 1, openStep: 2)) return;
        }

        if (_connected) Disconnect();
        ShowIdleHint();
        Notice.Show(this,
            Lang.T("无线没连上。最简单的办法：\n\n" +
            "① 把掌机用数据线插到电脑上；\n" +
            "② 再点一次「连接 → 无线连接」。\n\n" +
            "（插线只用来开通一次，之后只要掌机不重启，拔了线也能无线连。\n" +
            "另外请确认掌机和电脑连的是同一个 Wi-Fi。）",
            "Wi-Fi connection failed. Easiest fix:\n\n" +
            "1) Plug the device into the PC with a USB cable;\n" +
            "2) Choose Connect → Connect over Wi-Fi again.\n\n" +
            "(The cable is only needed once to enable Wi-Fi. After that you can unplug it until the device restarts.\n" +
            "Also make sure the device and PC are on the same Wi-Fi.)"),
            Lang.T("使用无线", "Use Wi-Fi"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    /// <summary>尝试连一个无线地址；成功就选为当前设备并开始投屏。失败不弹窗，让调用者接着试下一条路。</summary>
    private async Task<bool> TryWirelessAsync(string host, int port, int connectStep = -1, int openStep = -1)
    {
        BusyStep(Lang.F("正在连接 {0}:{1}…", "Connecting to {0}:{1}…", host, port),
                 connectStep >= 0 ? connectStep : null);
        bool ok = false;
        await Task.Run(() => ok = _adb.Connect($"{host}:{port}"));
        if (!ok) { Logger.W("无线连接失败：" + host + ":" + port); return false; }

        _cfg.WifiIp = host;
        _cfg.WifiPort = port;
        _cfg.Save();

        RefreshDevices();
        // 必须真的在设备列表里看到这个无线地址；不能拿 RefreshDevices 自动选的 USB 设备顶包
        // （否则会话还绑在数据线上，界面却说“可以拔线了”）
        var dev = _adb.ListDevices().FirstOrDefault(x => x.State == "device" && x.Serial.StartsWith(host));
        if (dev == null)
        {
            Logger.W("无线已连上但列表里没找到 " + host + ":" + port);
            return false;
        }
        _selectedDevice = dev;

        // 当前会话如果还绑在别的设备/数据线上，先断开，保证接下来真的走无线
        if (_connected && _session.Client.Serial != _selectedDevice.Serial) Disconnect();

        BusyStep(Lang.T("正在打开画面…", "Opening the video stream…"), openStep >= 0 ? openStep : null);
        await ConnectAsync();
        if (_connected)
        {
            StatusOk(Lang.F("已用无线连接 {0}，现在可以拔线了", "Connected to {0} over Wi-Fi; you can unplug the cable now", _selectedDevice.Model));
            Notice.Show(this,
                Lang.F("无线已经连上了（{0}:{1}）。\n\n现在可以把数据线拔掉，画面照常。\n" +
                "提醒两点：\n・掌机重启后无线会关掉，到时候插一下线再点一次「连接 → 无线连接」；\n" +
                "・无线受路由器影响，如果卡就换回插线。",
                "Connected over Wi-Fi ({0}:{1}).\n\nYou can unplug the USB cable; streaming continues.\n" +
                "Two notes:\n- After a device restart Wi-Fi turns off; plug in once and choose Connect → Connect over Wi-Fi again.\n" +
                "- Wi-Fi depends on your router; if it stutters, switch back to USB.", host, port),
                Lang.T("可以拔线了", "Cable can be unplugged"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return true;
        }
        return false;
    }

    /// <summary>
    /// mDNS 只能“发现”，不能把掌机变成无线。实测本机：`adb tcpip` 开的方式不会广播 mDNS，
    /// 只有掌机开了 Android 11+ “无线调试”才会出现——所以这条路只当补充，不做主路径。
    /// </summary>
    internal async Task ConnectByMdnsAsync()
    {
        string[] steps =
        {
            Lang.T("搜索局域网掌机", "Searching the local network"),
            Lang.T("连接掌机", "Connecting to device"),
            Lang.T("打开画面", "Opening the video stream"),
        };
        BeginBusy(Lang.T("正在搜索无线掌机…", "Looking for wireless devices…"),
            Lang.T("正在搜索局域网里的掌机…", "Searching for devices on the local network…"),
            Lang.T("大约 2~3 秒", "Takes about 2-3 seconds"), steps, 0);
        var svc = await Task.Run(() => _adb.MdnsServices());

        if (svc.Count == 0)
        {
            AdbDevice? usb = null;
            await Task.Run(() => usb = _adb.ListDevices().FirstOrDefault(d => d.State == "device" && d.IsUsb));
            EndBusy();
            if (!_connected) ShowIdleHint();

            if (usb != null && Notice.Show(this,
                    Lang.F("没搜到任何无线掌机——说明掌机现在还没开始广播，不是电脑的问题。\n\n" +
                    "检测到掌机正用数据线连着（{0}）。要不要现在开通无线？\n" +
                    "开通后就可以拔线（掌机重启后要再开一次）。",
                    "Nothing found. The device is not broadcasting right now; this is not a PC problem.\n\n" +
                    "A device is connected over USB ({0}). Enable wireless mode now?\n" +
                    "You can unplug the cable afterwards (re-enable it after a device restart).", usb.Model),
                    Lang.T("搜索无线掌机", "Discover wireless devices"), MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                await EnableWirelessAsync();
            }
            else
            {
                Notice.Show(this,
                    Lang.T("要用无线，掌机得先处于无线模式，两个办法：\n" +
                    "① 插着数据线，点「连接 → 无线连接」（最简单，它会自己开通）；\n" +
                    "② 或在掌机「开发者选项 → 无线调试」里打开（可能要输配对码）。\n\n" +
                    "如果只是想看画面，继续插线最稳，延迟也最低。",
                    "To use Wi-Fi the device must be in wireless mode. Two ways:\n" +
                    "1) With the USB cable plugged in, choose Connect → Connect over Wi-Fi (easiest);\n" +
                    "2) Or enable Developer options → Wireless debugging on the device (may need a pairing code).\n\n" +
                    "If you just want the picture, stay on USB: most stable and lowest latency."),
                    Lang.T("搜索无线掌机", "Discover wireless devices"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            return;
        }

        var pick = svc.Count == 1 ? svc[0] : ServicePrompt.Show(this, svc);
        if (pick == null) { EndBusy(); Status(Lang.T("已取消", "Cancelled")); if (!_connected) ShowIdleHint(); return; }
        await ConnectWirelessAsync(pick.Host, pick.Port, steps, connectStep: 1, openStep: 2);
    }

    private async Task ConnectWirelessAsync(string host, int port, string[]? steps = null, int connectStep = -1, int openStep = -1)
    {
        if (!_video.Busy)
        {
            string[] s = steps ?? new[]
            {
                Lang.T("连接掌机", "Connecting to device"),
                Lang.T("打开画面", "Opening the video stream"),
            };
            BeginBusy(Lang.T("正在用无线连接…", "Connecting over Wi-Fi…"),
                Lang.F("正在连接 {0}:{1}…", "Connecting to {0}:{1}…", host, port), "", s, 0);
        }
        BusyStep(Lang.F("正在连接 {0}:{1}…", "Connecting to {0}:{1}…", host, port),
                 connectStep >= 0 ? connectStep : null);
        bool ok = false;
        await Task.Run(() => ok = _adb.Connect($"{host}:{port}"));
        if (!ok)
        {
            EndBusy();
            if (!_connected) ShowIdleHint();
            Notice.Show(this,
                Lang.F("连不上 {0}:{1}。\n\n常见原因：\n" +
                "1) 掌机和电脑不在同一个 Wi-Fi（最常见，比如一个连了手机热点）；\n" +
                "2) 用的是「无线调试」，但还没配对（需要 6 位配对码）；\n" +
                "3) 路由器开了「客户端隔离」，不让设备互访；\n" +
                "4) 掌机重启过，之前的无线监听已失效。\n\n" +
                "最快的办法：插上数据线，点「连接 → 无线连接」。",
                "Cannot connect to {0}:{1}.\n\nCommon causes:\n" +
                "1) Device and PC are not on the same Wi-Fi (e.g. one is on a phone hotspot);\n" +
                "2) Using \"Wireless debugging\" without pairing (needs a 6-digit code);\n" +
                "3) The router has \"client isolation\" enabled;\n" +
                "4) The device restarted, so the wireless listener is gone.\n\n" +
                "Fastest fix: plug in the USB cable and choose Connect → Connect over Wi-Fi.", host, port),
                Lang.T("无线连接", "Wi-Fi connection"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _cfg.WifiIp = host;
        _cfg.WifiPort = port;
        _cfg.Save();

        RefreshDevices();
        var tcp = _adb.ListDevices().FirstOrDefault(x => x.State == "device" && x.Serial.StartsWith(host));
        if (tcp == null)
        {
            EndBusy();
            if (!_connected) ShowIdleHint();
            StatusBad(Lang.T("无线已连上，但没找到设备，请再点一次「连接 → 无线连接」", "Wi-Fi connected but device not found; try Connect → Connect over Wi-Fi again"));
            return;
        }
        _selectedDevice = tcp;
        // 会话若还绑在数据线/别的设备上，先断，否则后面 ConnectAsync 会直接返回，一拔线就掉
        if (_connected && _session.Client.Serial != _selectedDevice.Serial) Disconnect();
        BusyStep(Lang.T("正在打开画面…", "Opening the video stream…"), openStep >= 0 ? openStep : null);
        await ConnectAsync();
        if (_connected)
            StatusOk(Lang.F("已用无线连接 {0}，现在可以拔线了", "Connected to {0} over Wi-Fi; you can unplug the cable now", _selectedDevice.Model));
        else
        {
            EndBusy();
            if (!_connected) ShowIdleHint();
        }
    }

    /// <summary>
    /// 经典 TCP 模式：插线时让 adbd 改监听 5555，再读它的 WiFi 地址连上。
    /// 完全可逆（<see cref="RestoreUsbAsync"/>），不会改掌机任何用户数据。
    /// </summary>
    private async Task EnableWirelessAsync()
    {
        AdbDevice? usb = null;
        await Task.Run(() => usb = _adb.ListDevices().FirstOrDefault(d => d.State == "device" && d.IsUsb) ?? _selectedDevice);
        if (usb == null || !usb.IsUsb)
        {
            Notice.Show(this,
                Lang.T("这个操作需要先用数据线连着掌机。\n\n插上线、在掌机上点过「允许 USB 调试」之后，再点这里。\n（开通一次能用很久，但掌机重启后要再插线开一次）",
                    "This needs the device connected over USB.\n\nPlug in the cable and tap \"Allow USB debugging\" on the device first.\n(One setup lasts until the device restarts.)"),
                Lang.T("开通无线", "Enable Wi-Fi"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_connected && Notice.Show(this,
                Lang.T("开通无线会先断开当前画面（几秒钟），然后用无线自动重连。继续？", "Enabling Wi-Fi disconnects the current stream for a few seconds, then reconnects over Wi-Fi. Continue?"),
                Lang.T("开通无线", "Enable Wi-Fi"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;

        if (_connected) Disconnect();
        string[] steps =
        {
            Lang.T("把掌机切成无线模式", "Enabling wireless mode on the device"),
            Lang.T("找到掌机地址", "Finding the device address"),
            Lang.T("连接掌机", "Connecting to device"),
            Lang.T("打开画面", "Opening the video stream"),
        };
        BeginBusy(Lang.T("正在切换到无线…", "Switching to Wi-Fi…"),
            Lang.T("正在把掌机切成无线模式…", "Switching the device to wireless mode…"),
            Lang.T("掌机重启无线服务大约要 3~5 秒，请稍等", "Restarting the wireless service takes about 3-5 seconds"), steps, 0);

        var r = await Task.Run(() => _adb.TcpMode(usb.Serial, WirelessPort));
        if (!r.Ok)
        {
            EndBusy();
            ShowIdleHint();
            Notice.Show(this,
                Lang.T("掌机不接受切无线模式。\n\n", "The device refused to switch to wireless mode.\n\n") + (r.StdOut + r.StdErr).Trim() +
                Lang.T("\n\n有些新系统禁了这个用法，请改走掌机「开发者选项 → 无线调试」（需要输配对码）。\n掌机本身没有任何改动，继续插线用就行。",
                       "\n\nSome newer systems disable this; use Developer options → Wireless debugging on the device instead (needs a pairing code).\nNothing was changed on the device; keep using USB."),
                Lang.T("开通无线", "Enable Wi-Fi"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }

        BusyStep(Lang.T("等待掌机无线服务启动…", "Waiting for the wireless service to start…"), 1);
        await Task.Delay(2500);   // adbd 重启要时间，太快连不上

        BusyStep(Lang.T("正在读取掌机的 Wi-Fi 地址…", "Reading the device's Wi-Fi address…"), 1);
        string? ip = await Task.Run(() => _adb.WifiIp(usb.Serial));
        if (string.IsNullOrEmpty(ip)) ip = _cfg.WifiIp;
        if (string.IsNullOrEmpty(ip))
        {
            EndBusy();
            ShowIdleHint();
            Notice.Show(this,
                Lang.T("已经开通，但读不到掌机的 Wi-Fi 地址——通常是掌机还没连上路由器。\n" +
                "请在掌机「设置 → WLAN」连上和电脑同一个 Wi-Fi，然后用「连接 → 无线连接」再试一次。",
                "Wi-Fi mode is enabled, but the device's Wi-Fi address cannot be read (usually the device is not on Wi-Fi yet).\n" +
                "Connect the device to the same Wi-Fi in Settings → WLAN, then choose Connect → Connect over Wi-Fi again."),
                Lang.T("开通无线", "Enable Wi-Fi"), MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return;
        }
        await ConnectWirelessAsync(ip, WirelessPort, steps, connectStep: 2, openStep: 3);
    }

    internal async Task RestoreUsbAsync()
    {
        AdbDevice? dev = null;
        await Task.Run(() => dev = _selectedDevice ?? _adb.ListDevices().FirstOrDefault(d => d.State == "device"));
        if (dev == null)
        {
            Notice.Show(this, Lang.T("现在一台掌机都没连上，不用切。", "No device is connected right now."),
                Lang.T("切回仅用数据线", "Switch back to USB only"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        if (_connected && Notice.Show(this, Lang.T("会先断开当前画面。继续？", "The current stream will be disconnected first. Continue?"),
                Lang.T("切回仅用数据线", "Switch back to USB only"),
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;

        if (_connected) Disconnect();
        StatusInfo(Lang.T("正在切回仅用数据线…", "Switching back to USB only…"));
        await Task.Run(() => _adb.BackToUsb(dev.Serial));
        await Task.Delay(1500);
        RefreshDevices();
        Notice.Show(this,
            Lang.T("已切回仅用数据线（掌机上的无线监听已关闭）。\n以后插线就能用，延迟也是最低的。",
                   "Switched back to USB only (the wireless listener on the device is off).\nPlug in the cable to connect; latency is the lowest."),
            Lang.T("切回仅用数据线", "Switch back to USB only"), MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    private async Task ConnectAsync()
    {
        if (_connected) return;
        _switchMode = false;
        var dev = _selectedDevice;
        if (dev == null)
        {
            Notice.Show(this,
                Lang.T("现在没有可选的掌机。\n\n① 确认数据线插好、掌机弹过「允许 USB 调试」（勾上「一律允许」再点允许）；\n② 如果还不行，点「连接 → 快捷检查」，它会告诉你卡在哪一步。",
                       "No device available.\n\n1) Make sure the USB cable is plugged in and \"Allow USB debugging\" was accepted (tick \"Always allow\" first);\n2) If it still fails, choose Connect → Quick check to see what is wrong."),
                "MuMu Link", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        _miConnect.Enabled = false;
        _miWireless.Enabled = false;
        _miSwitch.Enabled = false;
        bool ownBusy = !_video.Busy;
        if (ownBusy)
        {
            BeginBusy(Lang.F("正在连接 {0}…", "Connecting to {0}…", dev.Model),
                Lang.T("正在启动投屏服务…", "Starting the streaming service…"),
                Lang.T("通常 2~5 秒；首次连接稍慢", "Usually 2-5 seconds (first time is slower)"),
                new[] { Lang.T("启动掌机端服务", "Starting device service"), Lang.T("打开画面", "Opening the video stream") }, 0);
        }
        // 画面区“正在启动投屏服务…”底下的进度条：按设备端启动阶段逐步推进（0..1）
        double[] stageFrac = { 0.08, 0.16, 0.28, 0.42, 0.56, 0.68, 0.78, 0.88, 0.96 };
        int stage = 0;
        var progress = new Progress<string>(s =>
        {
            double frac = stageFrac[Math.Min(stage++, stageFrac.Length - 1)];
            if (_video.Busy) BusyStep(s, progress: frac);
            else StatusInfo(s);
        });
        try
        {
            var opts = await Task.Run(() =>
            {
                var o = BuildOptions();
                o.DisplayId = ResolveDisplayId(dev.Serial);
                Logger.I($"投屏屏幕: display {o.DisplayId}（目标={EffectiveScreenTarget}）");
                return o;
            });
            ApplyLsfgToSession();
            _session.SetUpscale(_cfg.Current.FsrEnabled);
            _session.SetFsrSharpness(_cfg.Current.FsrSharpness);
            IntPtr hwnd = _video.RenderHandle;   // 在 UI 线程取好视频子窗口句柄再交给后台线程
            await Task.Run(() => _session.StartAsync(dev.Serial, opts, hwnd, progress)
                                  .WaitAsync(TimeSpan.FromSeconds(60)));
            // 先把“正在连接”提示收起来（不擦屏，等第一帧直接盖上去），后面还有停屏等操作
            ClearScreenHint();
            _connected = true;
            _screenOn = true;
            _lastPowerCmdTick = 0;
            if (_cfg.ScreenOffOnConnect)
            {
                // 默认打开：连上就把掌机屏幕熄掉（控制消息 type=10），投屏和触控不受影响
                try
                {
                    _screenOn = false;
                    _session.SetScreenPower(false);
                    Volatile.Write(ref _lastPowerCmdTick, Environment.TickCount64);
                }
                catch (Exception ex) { Logger.W("自动熄灭掌机屏幕失败: " + ex.Message); _screenOn = true; }
            }
            _cfg.LastDeviceSerial = dev.Serial;
            _cfg.Save();
            StatusOk(Lang.F("已连接 {0}", "Connected to {0}", dev.Model));
            _miDisconnect.Enabled = true;      // 菜单项固定叫“断开连接”，不改文字
            SetNavEnabled(true);
            _hud.Visible = _cfg.Hud;
            _video.Focus();
            _session.NotifyRenderSize(_video.ClientSize.Width, _video.ClientSize.Height);
            ApplyAllSettings();
            SyncScreenMenuCheck();
            StartScreenWatch(dev.Serial);
            StartScreenPowerWatch(dev.Serial);
        }
        catch (Exception e)
        {
            StatusBad(Lang.T("连接失败", "Connection failed"));
            Logger.E("连接失败", e);
            if (ownBusy)
            {
                EndBusy();
                ShowIdleHint();
            }
            Notice.Show(this, Lang.T("连接失败：\n\n", "Connection failed:\n\n") + (e.InnerException?.Message ?? e.Message) +
                Lang.T("\n\n常见原因：\n1) 掌机没有弹出或确认 USB 调试授权\n2) 掌机未开启 USB 调试\n3) 设备端服务被系统限制",
                       "\n\nCommon causes:\n1) USB debugging was not authorized on the device\n2) USB debugging is off\n3) The device service is blocked by the system"),
                "MuMu Link", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            _session.Stop();
        }
        finally
        {
            _miConnect.Enabled = true;
            _miWireless.Enabled = true;
            _miSwitch.Enabled = true;
        }
    }

    private void Disconnect()
    {
        StopScreenWatch();
        StopScreenPowerWatch();
        _session.Stop();
        _connected = false;
        ResetSwitchPauseWatch();
        _miDisconnect.Enabled = false;
        SetNavEnabled(false);
        Status(Lang.T("未连接", "Not connected"));
        ShowIdleHint();   // 断开后画面回到开机那张初始引导页（而不是“已断开”提示）
        _hud.Visible = false;
        _video.HideSurface();   // 隐藏视频子窗口，让父面板画出初始引导页
    }

    private void OnDisconnected(string? reason)
    {
        if (IsDisposed) return;
        bool wasSwitch = _switchMode;
        string? swHost = _switchHost;
        BeginInvoke(async () =>
        {
            StopScreenWatch();
            StopScreenPowerWatch();
            _connected = false;
            ResetSwitchPauseWatch();
            _miDisconnect.Enabled = false;
            SetNavEnabled(false);
            _hud.Visible = false;
            StatusBad(Lang.T("已断开：", "Disconnected: ") + (reason ?? Lang.T("连接中断", "connection lost")));
            if (wasSwitch)
            {
                SetScreenHint(Lang.T("连接断开了", "Connection lost"),
                    Lang.T("Switch 可能睡了、游戏退出了，或网络断了。\n确认 SysDVR 还在「TCP 桥接」模式后，点下面按钮重试。",
                           "The Switch may have slept, the game exited, or the network dropped.\nMake sure SysDVR is still in TCP Bridge mode, then click a button below to retry."),
                    ConnectHintButtons(switchFirst: true));
                if (_cfg.AutoReconnect && !string.IsNullOrEmpty(swHost))
                {
                    await Task.Delay(1500);
                    if (!_connected && !IsDisposed) await ConnectSwitchAsync(swHost!, _switchSerial, _switchVersion);
                }
                return;
            }
            SetScreenHint(Lang.T("连接断开了", "Connection lost"),
                Lang.T("掌机可能睡了、线松了，或无线监听已失效。\n插好线点下面「有线连接」重试；\n一直连不上就点「连接 → 快捷检查」。",
                       "The device may have slept, the cable loosened, or the wireless listener stopped.\nPlug in and click \"Connect via USB\" below to retry;\nif it keeps failing, choose Connect → Quick check."),
                ConnectHintButtons());
            if (_cfg.AutoReconnect)
            {
                await Task.Delay(1500);
                if (!_connected && !IsDisposed) await ConnectAsync();
            }
        });
    }

    /// <summary>画面比例变了（横竖屏切换）时，可选让窗口自动贴合，避免大片黑边。</summary>
    private void OnSessionResized(int w, int h)
    {
        if (!IsHandleCreated) return;
        BeginInvoke(() =>
        {
            _lastSessionW = w;
            _lastSessionH = h;
            _stRes.Text = $"{w}×{h}";
            if (_autoFitWindow && !_fullscreen && w > 0 && h > 0) FitWindowToPicture();
        });
    }

    private void FitWindowToPicture()
    {
        if (_lastSessionW <= 0 || _lastSessionH <= 0 || _fullscreen) return;
        if (WindowState != FormWindowState.Normal) return;

        // 保持当前画面高度不变，把宽度调成与画面同比例，消除大片黑边
        int videoH = _video.ClientSize.Height;
        if (videoH <= 0) return;
        int wantVideoW = (int)Math.Round(videoH * (_lastSessionW / (double)_lastSessionH));
        int delta = wantVideoW - _video.ClientSize.Width;
        if (Math.Abs(delta) < 10) return;

        int maxW = Screen.FromControl(this).WorkingArea.Width - 40;
        Width = Math.Clamp(Width + delta, MinimumSize.Width, maxW);
    }

    // ---------------- 统计 ----------------

    private void ResetSwitchPauseWatch()
    {
        _lastFrameTotal = -1;
        _lastFrameAtTs = 0;
        _switchPausedHintShown = false;
        _switchPauseHintStage = 0;
    }

    /// <summary>
    /// Switch 回桌面 / 游戏暂停时，SysDVR 只录游戏画面，视频包会完全停掉，
    /// 画面就定在最后一帧（或黑屏）——这里按帧计数判断，2.5 秒没有新帧就在画面区说明原因，
    /// 回到游戏新帧一到就自动撤掉提示，不用用户重连。
    /// 若连上后一帧都没出过、再过几秒仍然没有：多半是这个游戏没开“录屏”权限（SysDVR 官方限制，
    /// 需要装 dvr-patches 补丁），把提示升级成解决办法。
    /// </summary>
    private void UpdateSwitchPauseHint(LinkStats s)
    {
        if (!_switchMode) return;
        long now = Stopwatch.GetTimestamp();
        long total = s.TotalFrames;
        if (total != _lastFrameTotal || _lastFrameAtTs == 0)
        {
            if (_lastFrameTotal == -1) _switchFrameBase = total;
            _lastFrameTotal = total;
            _lastFrameAtTs = now;
            if (_switchPausedHintShown)
            {
                _switchPausedHintShown = false;
                _switchPauseHintStage = 0;
                _video.ClearHintKeepFrame();
                _video.ShowSurface();
                StatusOk(Lang.T("已连接 Nintendo Switch（SysDVR）", "Connected to Nintendo Switch (SysDVR)"));
            }
            return;
        }
        double idleMs = ScrcpyClient.TimestampToMs(_lastFrameAtTs, now);
        if (!_switchPausedHintShown)
        {
            if (idleMs < 2500) return;
            _switchPausedHintShown = true;
            _switchPauseHintStage = 1;
            ShowSwitchPauseHint(noRecording: false);
            return;
        }
        if (_switchPauseHintStage == 1 && total <= _switchFrameBase && idleMs >= 9000)
        {
            _switchPauseHintStage = 2;
            ShowSwitchPauseHint(noRecording: true);
        }
    }

    private void ShowSwitchPauseHint(bool noRecording)
    {
        if (!noRecording)
        {
            SetScreenHint(Lang.T("Switch 现在没有画面", "Switch is not streaming video"),
                Lang.T("SysDVR 只投游戏画面：Switch 回到桌面、游戏暂停或退出时，画面会停在这里。\n回到游戏就会自动恢复，不用重连。",
                       "SysDVR only captures games: when the Switch is on the home menu, or the game is paused/closed, the picture stops here.\nGo back into a game and it resumes automatically — no need to reconnect."));
            StatusBad(Lang.T("Switch 没有画面：回到游戏会自动恢复", "No Switch video: return to a game to resume"));
            return;
        }
        // 连上后一直没帧：区分“游戏没开录屏权限（SysDVR 官方限制，要装 dvr-patches）”与回桌面/暂停
        SetScreenHint(Lang.T("Switch 一直没画面？", "Still no picture from the Switch?"),
            Lang.T(
                "如果你现在就在游戏里：这个游戏多半没开「录屏」权限，SysDVR 抓不到它（比如《机战V》）。\n" +
                "验证：Switch 上长按截屏键，存不了 30 秒视频就是它；去 Switch 的「SysDVR 设置」里装 DVR 补丁（dvr-patches）再重新进游戏。\n" +
                "如果只是回到了 Switch 桌面或暂停了游戏：回游戏就会自动恢复，不用重连。",
                "If you are in a game right now: it probably has screen recording disabled, so SysDVR cannot capture it (e.g. Super Robot Wars V).\n" +
                "Check: hold the Capture button on the Switch — if it cannot save a 30-second clip, install the DVR patches (dvr-patches) from \"SysDVR Settings\" on the Switch, then relaunch the game.\n" +
                "If the Switch is just on the home menu or the game is paused: go back to the game and it resumes automatically."));
        StatusBad(Lang.T("一直没画面？在游戏里的话：该游戏没开录屏，要装 dvr-patches 补丁",
                          "Still no picture? In a game: screen recording is off — install dvr-patches"));
    }

    private void RefreshStats()
    {
        _session.Stats.Sample();
        var s = _session.Stats;
        if (!_connected) return;
        UpdateSwitchPauseHint(s);

        // 实际输出帧率：数 Renderer 真正 Present 的次数（开补帧后应≈源帧率×(倍率)）
        long outp = _session.Pump?.OutputPresents ?? 0;
        long nowOut = Stopwatch.GetTimestamp();
        if (outp > 0)
        {
            if (_lastOutPresentTs != 0 && nowOut > _lastOutPresentTs && outp >= _lastOutPresent)
                _outFps = (outp - _lastOutPresent) * (double)Stopwatch.Frequency / (nowOut - _lastOutPresentTs);
            _lastOutPresent = outp;
            _lastOutPresentTs = nowOut;
        }
        bool lsfgOn = _cfg.LsfgEnabled;
        int target = _cfg.LsfgTargetFps;
        double dispFps = lsfgOn && _outFps > 0 ? _outFps : s.Fps;

        _stFps.Text = $"FPS {dispFps:F0}" + (lsfgOn && _session.LsfgActive ? (target > 0 ? $" (→{target})" : $" ({_cfg.LsfgGeneratedFrames + 1}x)") : "");
        _stLat.Text = Lang.F("管线 {0:F1} ms", "Pipeline {0:F1} ms", s.PipelineMs);
        _stRes.Text = $"{_session.FrameWidth}×{_session.FrameHeight}";
        _stBackend.Text = $"{_session.ActiveVideoCodecName} / {_session.DecoderName}";

        if (_cfg.Hud)
        {
            // 把当前参数设置也叠到 HUD 上：补帧方案/目标 与 编码/码率/清晰度/显示方式
            string fgInfo = !_cfg.LsfgEnabled
                ? Lang.T("补帧 关", "Frame gen off")
                : Lang.T($"补帧 {(LsfgMode == "builtin" ? "内置" : "小黄鸭")}{(LsfgMode == "builtin" && _cfg.LsfgFlowScale == 2 ? Lang.T("·精细", "·fine") : "")} · {LsfgModeText()} · 最高 {_cfg.LsfgGeneratedFrames + 1}x",
                         $"Frame gen {(LsfgMode == "builtin" ? "built-in" : "Lossless")}{(LsfgMode == "builtin" && _cfg.LsfgFlowScale == 2 ? "·fine" : "")} · {LsfgModeText()} · max {_cfg.LsfgGeneratedFrames + 1}x")
                  + (_session.LsfgActive ? "" : Lang.T("（未生效）", " (inactive)"));
            // 分段计时：hold 是真帧被压住的时间（补帧新增延迟），gen 只是命令提交耗时
            if (_session.LsfgActive && _cfg.LsfgEnabled)
                fgInfo += Lang.F(" · 压帧{0:F1}ms/补{1}张", " · hold {0:F1}ms/+{1}",
                    _session.LsfgHoldMs, _session.LsfgLastN);
            string scaleTxt = _cfg.Current.ScaleMode switch
            {
                1 => Lang.T("铺满", "Stretch"),
                2 => "1:1",
                _ => Lang.T("保持比例", "Fit"),
            };
            string cfgInfo = _switchMode
                ? Lang.F("SysDVR · H.264 720p30 · 清晰{0:0}% · {1}",
                         "SysDVR · H.264 720p30 · sharp {0:0}% · {1}", _cfg.Current.Sharpen * 100, scaleTxt)
                  + (_cfg.Current.FsrEnabled ? Lang.T(" · 超分", " · FSR") : "")
                : Lang.F("编码 {0} · {1:0.#}M · 限{2}帧 · 清晰{3:0}% · {4}",
                    "Video {0} · {1:0.#}M · cap {2}fps · sharp {3:0}% · {4}",
                    _session.ActiveVideoCodecName, _cfg.Current.VideoBitRate / 1_000_000.0,
                    _cfg.Current.MaxFps, _cfg.Current.Sharpen * 100, scaleTxt)
                  + (_cfg.Current.FsrEnabled ? Lang.T(" · 超分", " · FSR") : "");
            _hud.SetData(dispFps, s.PipelineMs, s.PipelineMaxMs, s.DecodeMs, s.RenderMs, s.BitrateMbps,
                         s.DroppedPackets, _session.Audio.BufferedMs,
                         _session.FrameWidth, _session.FrameHeight, fgInfo, cfgInfo);
            _hud.Visible = true;
            PlaceHud();
        }
        else _hud.Visible = false;

        long now = Stopwatch.GetTimestamp();
        if (_lastStatsLogTs == 0) _lastStatsLogTs = now;
        if (ScrcpyClient.TimestampToMs(_lastStatsLogTs, now) >= 2000)
        {
            _lastStatsLogTs = now;
            var pump = _session.Pump;
            Logger.I($"STATS fps={s.Fps:F1} outfps={_outFps:F1} outp={outp} lsfg={(lsfgOn ? _cfg.LsfgGeneratedFrames + 1 : 0)} target={target} dfps={s.DecodeFps:F1} pipeline={s.PipelineMs:F1}ms peak={s.PipelineMaxMs:F1}ms " +
                     $"decode={s.DecodeMs:F1}ms(dmax={s.DecodeMaxMs:F1}) render={s.RenderMs:F1}ms(rmax={s.RenderMaxMs:F1}) dec={_session.DecoderName} " +
                     $"bitrate={s.BitrateMbps:F2}Mbps drop={s.DroppedPackets} audioBuf={_session.Audio.BufferedMs}ms " +
                     $"audioUnder={_session.Audio.Underruns} res={_session.FrameWidth}x{_session.FrameHeight}" +
                     (_session.LsfgActive
                         ? $" fgGen={_session.LsfgGenMs:F1}ms fgHold={_session.LsfgHoldMs:F1}ms fgN={_session.LsfgLastN} hz={(_session.RefreshMs > 0.5 ? 1000.0 / _session.RefreshMs : 0):F0}"
                         : "") +
                     (pump == null ? "" : $" submit={pump.Submits} present={pump.Presents} skipVis={pump.SkippedInvisible} slow={pump.SlowPresents}"));
        }
    }

    /// <summary>把 HUD 摆到用户选的角落，并避开菜单条遮挡。</summary>
    private void PlaceHud()
    {
        if (_hud == null || _video == null || !IsHandleCreated || !_video.IsHandleCreated) return;
        const int margin = 10;
        int w = _hud.Width, h = _hud.Height;
        int pw = Math.Max(1, _video.ClientSize.Width);
        int ph = Math.Max(1, _video.ClientSize.Height);
        int x = (_cfg.HudCorner == 1 || _cfg.HudCorner == 3) ? pw - w - margin : margin;
        int y = (_cfg.HudCorner == 2 || _cfg.HudCorner == 3) ? ph - h - margin : margin;
        // HUD 是独立的顶层透明小窗口，位置要换算成屏幕坐标（相对画面区左上角）
        var origin = _video.PointToScreen(Point.Empty);
        _hud.Location = new Point(origin.X + Math.Max(margin, x), origin.Y + Math.Max(margin, y));
    }

    /// <summary>同步菜单上「使用设备声音」「熄灭掌机屏幕」的勾选（其余开关都在设置弹窗里）。</summary>
    private void SyncMenuChecks()
    {
        if (_miAudio != null) _miAudio.Checked = _cfg.Current.AudioEnabled;
        if (_miLsfg != null)
        {
            _miLsfg.Checked = _cfg.LsfgEnabled;
            _miLsfg.Text = _cfg.LsfgTargetFps > 0
                ? Lang.T($"帧生成（目标 {_cfg.LsfgTargetFps} 帧）", $"Frame generation (target {_cfg.LsfgTargetFps} fps)")
                : Lang.T($"帧生成（补帧 {_cfg.LsfgGeneratedFrames + 1}x）", $"Frame generation ({_cfg.LsfgGeneratedFrames + 1}x)");
        }
        if (_miFsr != null) _miFsr.Checked = _cfg.Current.FsrEnabled;
        if (_miHud != null) _miHud.Checked = _cfg.Hud;
        SyncScreenMenuCheck();
    }

    /// <summary>菜单里「熄灭掌机屏幕」：连接后显示实际状态，未连接时显示默认偏好。</summary>
    private void SyncScreenMenuCheck()
    {
        if (_miScreenOff == null) return;
        _miScreenOff.Checked = _connected && !_switchMode ? !_screenOn : _cfg.ScreenOffOnConnect;
        // Switch（SysDVR）不能遥控熄屏：菜单项保持可点，点了底栏红字说明原因
    }

    // ---------------- 全屏 ----------------

    private void ToggleFullscreen()
    {
        if (!_fullscreen)
        {
            _prevWindow = WindowState;
            _prevSize = ClientSize;
            _status.Visible = false;
            _settings.Visible = false;
            FormBorderStyle = FormBorderStyle.None;
            WindowState = FormWindowState.Normal;
            Bounds = Screen.FromControl(this).Bounds;
            _fullscreen = true;
            EnterOverlayMenu();
        }
        else
        {
            ExitOverlayMenu();
            FormBorderStyle = FormBorderStyle.Sizable;
            _status.Visible = true;
            WindowState = _prevWindow;
            ClientSize = _prevSize;
            _fullscreen = false;
        }
        _video.Focus();
        _session.NotifyRenderSize(_video.ClientSize.Width, _video.ClientSize.Height);
    }

    // ---------------- 全屏时的悬浮菜单 ----------------

    private System.Windows.Forms.Timer? _edgeTimer;
    private DateTime _menuHideAt = DateTime.MaxValue;
    private const int EdgeTriggerPx = 6;
    private static readonly TimeSpan MenuHideDelay = TimeSpan.FromSeconds(3);

    /// <summary>
    /// 全屏时菜单不再停靠（会把画面往下顶一截，每次唤出都跳一下），改成贴在顶上当浮层：
    /// 鼠标划到上边缘出现，移开 3 秒自动收回。
    /// </summary>
    private void EnterOverlayMenu()
    {
        _menu.Dock = DockStyle.None;
        _menu.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
        _menu.SetBounds(0, 0, ClientSize.Width, Math.Max(26, _menu.PreferredSize.Height));
        _menu.BringToFront();          // 不提到最前会被 Dock=Fill 的画面盖住
        _menu.Visible = false;
        _menuHideAt = DateTime.MaxValue;
        Logger.I($"已进入全屏：菜单改浮层，bounds={_menu.Bounds} visible={_menu.Visible} form={this.Bounds}");

        if (_edgeTimer == null)
        {
            _edgeTimer = new System.Windows.Forms.Timer { Interval = 120 };
            _edgeTimer.Tick += (_, _) => PollMenuEdge();
        }
        _edgeTimer.Start();
    }

    private void ExitOverlayMenu()
    {
        _edgeTimer?.Stop();
        _menu.Dock = DockStyle.Top;
        _menu.Visible = true;
        _menu.SendToBack();            // 恢复原来的 z 序，画面重新拿回最前
        Logger.I("已退出全屏：菜单恢复停靠");
    }

    private void PollMenuEdge()
    {
        if (!_fullscreen || IsDisposed) return;
        if (!Win32.GetCursorPos(out var pt)) return;

        var top = PointToScreen(Point.Empty);
        var menu = new Rectangle(PointToScreen(_menu.Location), _menu.Size);
        bool inside = pt.X >= menu.X && pt.X < menu.X + menu.Width &&
                      pt.Y >= menu.Y && pt.Y < menu.Y + menu.Height;
        bool atTopEdge = pt.Y <= top.Y + EdgeTriggerPx;
        // 下拉菜单开着时绝不能收，否则一点“参数”子菜单就消失
        bool dropdownOpen = _menu.Items.OfType<ToolStripDropDownItem>().Any(i => i.HasDropDown && i.DropDown.Visible);

        if (atTopEdge || inside || dropdownOpen)
        {
            if (!_menu.Visible) { _menu.Visible = true; _menu.BringToFront(); Logger.D($"菜单浮层出现 edge={atTopEdge} inside={inside} drop={dropdownOpen}"); }
            _menuHideAt = DateTime.MaxValue;
        }
        else if (_menu.Visible && _menuHideAt == DateTime.MaxValue)
        {
            _menuHideAt = DateTime.Now + MenuHideDelay;
        }
        else if (_menu.Visible && DateTime.Now >= _menuHideAt)
        {
            _menu.Visible = false;
            _video.Focus();            // 焦点还给画面，不然键盘注入会失效
            Logger.D("菜单浮层收起");
        }
    }

    private FormWindowState _prevWindow = FormWindowState.Normal;
    private Size _prevSize = new(1180, 760);

    // ---------------- 截图 / 自检 ----------------

    internal void TakeScreenshot()
    {
        if (_switchMode && _connected)
        {
            StatusBad(Lang.T("Switch 上暂不支持截图，请用 Switch 自带的截图键", "Screenshots are not supported on Switch; use the Switch capture button"));
            return;
        }
        if (!_connected || _selectedDevice == null) { StatusBad(Lang.T("未连接，无法截图", "Not connected; cannot take screenshot")); return; }
        try
        {
            string dir = Path.Combine(AppPaths.DataDir, "shots");
            Directory.CreateDirectory(dir);
            string local = Path.Combine(dir, $"shot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            var r = _adb.Shell(_selectedDevice.Serial, "screencap -p /sdcard/mumulink_shot.png", 15000);
            if (!r.Ok) { StatusBad(Lang.T("截图失败", "Screenshot failed")); return; }
            var pull = _adb.Run($"-s {_selectedDevice.Serial} pull /sdcard/mumulink_shot.png \"{local}\"", 20000);
            _adb.Shell(_selectedDevice.Serial, "rm -f /sdcard/mumulink_shot.png", 8000);
            if (pull.Ok) StatusOk(Lang.F("截图已保存：{0}", "Screenshot saved: {0}", local));
            else StatusBad(Lang.T("截图拉取失败", "Failed to copy screenshot"));
        }
        catch (Exception e) { Logger.E("截图异常", e); StatusBad(Lang.T("截图异常", "Screenshot error")); }
    }

    internal async Task RunSelfTestAsync()
    {
        var report = new System.Text.StringBuilder();
        void Log(string line) { report.AppendLine(line); Logger.I("SELFTEST " + line); }

        try
        {
            await Task.Delay(2500);
            Log($"设备={_session.DeviceName} 分辨率={_session.FrameWidth}x{_session.FrameHeight} 编码={_session.ActiveVideoCodecName}");

            var sw = Stopwatch.StartNew();
            long frames0 = _session.Stats.TotalFrames;
            int w = Math.Max(2, _session.FrameWidth), h = Math.Max(2, _session.FrameHeight);
            await Task.Run(async () =>
            {
                bool dir = false;
                while (sw.Elapsed.TotalSeconds < 10)
                {
                    int y0 = dir ? h / 4 : h * 3 / 4, y1 = dir ? h * 3 / 4 : h / 4;
                    for (int i = 0; i <= 8; i++)
                    {
                        int y = y0 + (y1 - y0) * i / 8;
                        _session.SendTouch(i == 0 ? ControlMsg.ActionDown : ControlMsg.ActionMove, 1, w / 2, y, 1f, 0);
                        await Task.Delay(25);
                    }
                    _session.SendTouch(ControlMsg.ActionUp, 1, w / 2, y1, 0f, 0);
                    dir = !dir;
                }
            });
            double fps = (_session.Stats.TotalFrames - frames0) / sw.Elapsed.TotalSeconds;
            Log($"10s 平均帧率={fps:F1} fps 管线均值={_session.Stats.PipelineMs:F1}ms 峰值={_session.Stats.PipelineMaxMs:F1}ms");

            for (int round = 0; round < 3; round++)
            {
                long? t = MeasureInputToFrame(() => _session.SendSimple(ControlMsg.TypeCollapsePanels));
                Log($"交互延迟 第{round + 1}次 = " + (t == null ? "未观察到画面变化" : $"{t:F0}ms"));
                await Task.Delay(1200);
            }

            Log($"音频：缓冲={_session.Audio.BufferedMs}ms 欠载={_session.Audio.Underruns} 裁剪={_session.Audio.TrimmedFloats}");
        }
        catch (Exception e) { Log("自检异常: " + e); }

        try
        {
            string path = Path.Combine(AppPaths.DataDir, $"selftest-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, report.ToString());
            Logger.I("自检报告: " + path);
            if (!IsDisposed) BeginInvoke(() => StatusOk(Lang.F("自检完成：{0}", "Self-test finished: {0}", path)));
        } catch { }
    }

    private long? MeasureInputToFrame(Action trigger)
    {
        var tcs = new TaskCompletionSource<long>();
        long start = Stopwatch.GetTimestamp();
        long baselineFrames = _session.Stats.TotalFrames;

        void Handler()
        {
            if (_session.Stats.TotalFrames <= baselineFrames) return;
            tcs.TrySetResult((long)ScrcpyClient.TimestampToMs(start, Stopwatch.GetTimestamp()));
        }

        _session.FrameArrived += Handler;
        try
        {
            trigger();
            return Task.WhenAny(tcs.Task, Task.Delay(3000)).Result == tcs.Task ? tcs.Task.Result : (long?)null;
        }
        finally { _session.FrameArrived -= Handler; }
    }

    // ---------------- 输入 ----------------

    private void OnVideoMouseDown(object? sender, MouseEventArgs e)
    {
        if (!_connected || !_cfg.Current.MouseAsTouch) return;
        if (e.Button == MouseButtons.Left &&
            _session.MapClientPoint(e.X, e.Y, _video.ClientSize.Width, _video.ClientSize.Height, out int vx, out int vy))
        {
            _mouseDown = true;
            _session.SendTouch(ControlMsg.ActionDown, 0, vx, vy, 1f, ControlMsg.ButtonLeft);
        }
    }

    private void OnVideoMouseMove(object? sender, MouseEventArgs e)
    {
        if (!_connected || !_mouseDown) return;
        if (_session.MapClientPoint(e.X, e.Y, _video.ClientSize.Width, _video.ClientSize.Height, out int vx, out int vy))
            _session.SendTouch(ControlMsg.ActionMove, 0, vx, vy, 1f, ControlMsg.ButtonLeft);
    }

    private void OnVideoMouseUp(object? sender, MouseEventArgs e)
    {
        if (_mouseDown) ReleaseMouse();
        // 全屏没有停靠菜单条，右键画面弹出菜单（和主菜单同样的内容与状态）
        if (e.Button == MouseButtons.Right && _fullscreen)
        {
            Logger.D($"全屏右键菜单 at {e.Location}");
            ShowVideoContextMenu(e.Location);
        }
    }

    // ---------------- 全屏时的右键菜单 ----------------

    /// <summary>
    /// 把整棵主菜单按当前状态拷一份当右键菜单弹出：勾选、禁用、换一台设备都是实时状态。
    /// 不直接复用主菜单的菜单项，因为一个 ToolStripItem 只能属于一个父级，挪过去主菜单就空了。
    /// </summary>
    private void ShowVideoContextMenu(Point clientPt)
    {
        // 坑：曾经每次新建菜单并在 Closed 里立即 Dispose —— WinForms 的模态菜单过滤器
        // （ToolStripManager.ModalMenuFilter）在关闭后处理下一个鼠标消息时还会调用
        // CloseActiveDropDown → SetVisibleCore → CreateHandle，访问已销毁的对象抛
        // ObjectDisposedException；这个异常发生在消息泵预翻译阶段，Application.ThreadException
        // 兜不住，进程直接被杀（2026-12-29 22:12/22:28 两次闪退，事件日志 APPCRASH 0xe0434352）。
        // 修法：整个窗体生命周期只建一个实例，每次打开只重建 Items，永不 Dispose。
        if (_videoCtx != null && _videoCtx.Visible) return;   // 已弹着就不重复弹
        RefreshDevicesMenuAsync();    // 让「连接 → 换一台设备」拿到最新列表
        if (_videoCtx == null)
        {
            _videoCtx = new ContextMenuStrip
            {
                Renderer = new ToolStripDarkRenderer(),
                BackColor = Theme.PanelBack,
                ForeColor = Theme.Text,
                Font = Theme.UiFont,
                ShowCheckMargin = true,
                ShowImageMargin = false,
            };
            _videoCtx.Closed += (_, _) =>
            {
                Logger.D("全屏右键菜单已关闭");
                if (!IsDisposed) _video.Focus();   // 焦点还给画面，键盘注入才不会断
            };
        }
        var ctx = _videoCtx;
        ctx.Items.Clear();
        foreach (ToolStripItem it in _menu.Items)
        {
            // 注意用 Available 而不是 Visible：全屏时主菜单条本身是隐藏的（浮层收起），
            // 隐藏的 MenuStrip 里所有项的 Visible 都是 false，用 Visible 过滤会一个都拷不到。
            if (it is ToolStripMenuItem mi && mi.Available) ctx.Items.Add(CloneMenuItem(mi));
        }
        ctx.Show(_video, clientPt);
        Logger.D($"全屏右键菜单已弹出 items={ctx.Items.Count} visible={ctx.Visible}");
    }

    /// <summary>拷一个主菜单项：叶子项点击转给原菜单项执行；带子菜单的每次展开按源项重建（设备列表是异步刷新的）。</summary>
    private ToolStripMenuItem CloneMenuItem(ToolStripMenuItem src)
    {
        var dst = new ToolStripMenuItem(src.Text)
        {
            Checked = src.Checked,
            Enabled = src.Enabled,
            CheckOnClick = src.CheckOnClick,
            ForeColor = Theme.Text,
        };
        if (src.HasDropDownItems || ReferenceEquals(src, _miDevices))
        {
            FillCloneItems(dst, src);
            dst.DropDownOpening += (_, _) =>
            {
                if (dst.DropDownItems.Count != src.DropDownItems.Count) FillCloneItems(dst, src);
            };
        }
        else
        {
            dst.Click += (_, _) => src.PerformClick();
        }
        return dst;
    }

    private void FillCloneItems(ToolStripMenuItem dst, ToolStripMenuItem src)
    {
        dst.DropDownItems.Clear();
        foreach (ToolStripItem child in src.DropDownItems)
        {
            switch (child)
            {
                case ToolStripSeparator:
                    dst.DropDownItems.Add(new ToolStripSeparator());
                    break;
                case ToolStripMenuItem cm when cm.Available:
                    dst.DropDownItems.Add(CloneMenuItem(cm));
                    break;
            }
        }
        // 设备列表还没查回来时先放一条占位，保证有子菜单箭头，展开时会重建
        if (dst.DropDownItems.Count == 0)
            dst.DropDownItems.Add(new ToolStripMenuItem(Lang.T("（暂时没有）", "(none)")) { Enabled = false });
    }

    private void ReleaseMouse()
    {
        _mouseDown = false;
        var local = _video.PointToClient(Cursor.Position);
        if (_session.MapClientPoint(local.X, local.Y, _video.ClientSize.Width, _video.ClientSize.Height, out int vx, out int vy))
            _session.SendTouch(ControlMsg.ActionUp, 0, vx, vy, 0f, 0);
        else _session.SendTouch(ControlMsg.ActionUp, 0, 0, 0, 0f, 0);
    }

    private void OnVideoMouseWheel(object? sender, MouseEventArgs e)
    {
        if (!_connected) return;
        if (_session.MapClientPoint(e.X, e.Y, _video.ClientSize.Width, _video.ClientSize.Height, out int vx, out int vy))
            _session.SendScroll(vx, vy, 0, e.Delta / 120f * 2f, 0);
    }

    private static int MapKey(Keys k) => k switch
    {
        Keys.Escape => AndroidKey.Escape,
        Keys.Enter => AndroidKey.Enter,
        Keys.Back or Keys.Delete => AndroidKey.Backspace,
        Keys.Tab => AndroidKey.Tab,
        Keys.Space => AndroidKey.Space,
        Keys.Up => AndroidKey.DpadUp,
        Keys.Down => AndroidKey.DpadDown,
        Keys.Left => AndroidKey.DpadLeft,
        Keys.Right => AndroidKey.DpadRight,
        Keys.Home => AndroidKey.Home,
        Keys.VolumeUp => AndroidKey.VolumeUp,
        Keys.VolumeDown => AndroidKey.VolumeDown,
        >= Keys.A and <= Keys.Z => AndroidKey.A + (k - Keys.A),
        >= Keys.D0 and <= Keys.D9 => AndroidKey.Num0 + (k - Keys.D0),
        _ => -1,
    };

    private void OnVideoKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.KeyCode == Keys.F11) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F9) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.KeyCode == Keys.Escape && _fullscreen) { ToggleFullscreen(); e.Handled = true; return; }
        if (e.KeyCode == Keys.F1) { SendAndroidKey(AndroidKey.Back); return; }
        if (e.KeyCode == Keys.F2) { SendAndroidKey(AndroidKey.Home); return; }
        if (e.KeyCode == Keys.F3) { SetDeviceScreenOff(_screenOn, persist: false); return; }
        if (!_connected) return;

        // 键盘当手柄：绑定了手柄键的按键只发给虚拟手柄，不再当安卓按键发
        if (_session.HandleKeyGamepad((int)e.KeyCode, true)) { e.Handled = true; e.SuppressKeyPress = true; return; }

        int code = MapKey(e.KeyCode);
        if (code > 0) { _session.SendKey(ControlMsg.ActionDown, code); e.Handled = true; }
    }

    private void OnVideoKeyUp(object? sender, KeyEventArgs e)
    {
        if (!_connected) return;
        if (_session.HandleKeyGamepad((int)e.KeyCode, false)) { e.Handled = true; return; }
        int code = MapKey(e.KeyCode);
        if (code > 0) { _session.SendKey(ControlMsg.ActionUp, code); e.Handled = true; }
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        Theme.DarkTitleBar(this);
        // HUD 小窗口归属主窗口：始终压在投屏画面之上、主窗口最小化时一起隐藏
        try { _hud.Owner = this; PlaceHud(); } catch { }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_resetting) { try { SaveSettings(); } catch { } }
        try { StopScreenWatch(); StopScreenPowerWatch(); } catch { }
        try { _uiTimer.Stop(); _session.Dispose(); } catch { }
        try { _videoCtx?.Dispose(); _videoCtx = null; } catch { }
        try { _hud?.Close(); } catch { }
        // 退出前收掉自己拉起的 adb daemon：它常驻后会锁着 runtime\adb.exe，发布包文件夹删不掉/改不了名
        try { _adb.ShutdownOwnServer(); } catch { }
        base.OnFormClosing(e);
    }
}
