using System.Diagnostics;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Config;
using MuMuLink.Core.Input;
using MuMuLink.Core.Link;
using MuMuLink.Core.Scrcpy;
using MuMuLink.Core.Utils;

namespace MuMuLink.App;

public sealed class MainForm : Form
{
    private readonly AdbManager _adb;
    private readonly LinkSession _session;
    private readonly AppConfig _cfg;
    private readonly CliOptions _cli;

    private MenuStrip _menu = null!;
    private VideoPanel _video = null!;
    private StatusStrip _status = null!;
    private ToolStripStatusLabel _stMain = null!, _stFps = null!, _stLat = null!, _stRes = null!, _stBackend = null!;
    private Theme.HudPanel _hud = null!;
    private SettingsPanel _settings = null!;
    private System.Windows.Forms.Timer _uiTimer = null!;

    // 菜单项（需要动态改文字/勾选状态）
    private ToolStripMenuItem _miConnect = null!, _miHud = null!, _miFullscreen = null!, _miPanel = null!,
                              _miScreenOff = null!, _miDevices = null!, _miScale = null!, _miAutoFit = null!,
                              _miAutoReconnect = null!, _hudPosItems = null!, _miAudio = null!,
                              _miWireless = null!, _miDisconnect = null!;
    private readonly List<ToolStripMenuItem> _sharpItems = new();
    private readonly List<ToolStripMenuItem> _screenItems = new();
    // 菜单条右侧的安卓三大金刚键
    private ToolStripButton _btnBack = null!, _btnHome = null!, _btnRecents = null!;
    private readonly Dictionary<ToolStripButton, string> _navGlyphs = new();
    private readonly List<ToolStripMenuItem> _scaleItems = new();
    private readonly List<ToolStripMenuItem> _deviceItems = new();
    private readonly List<ToolStripMenuItem> _presetItems = new();
    // 全屏右键菜单：整个生命周期只建一次、只复用不销毁（见 ShowVideoContextMenu 注释）
    private ContextMenuStrip? _videoCtx;

    private AdbDevice? _selectedDevice;
    private bool _connected;
    private bool _fullscreen;
    private bool _mouseDown;
    private bool _screenOn = true;
    private bool _autoFitWindow = true;
    private bool _applyingProfile;
    private long _lastStatsLogTs;
    private int _lastSessionW, _lastSessionH;

    public MainForm(string[] args)
    {
        _cli = CliOptions.Parse(args);
        _screenCliOverride = _cli.ScreenTarget;
        _cfg = AppConfig.Load();
        Lang.Set(_cfg.Language);
        if (_cli.DebugLog) Logger.MinLevel = Logger.Level.Debug;
        if (!string.IsNullOrEmpty(_cli.DecoderBackend)) _cfg.DecoderBackend = _cli.DecoderBackend;
        _autoFitWindow = _cfg.AutoFitWindow;

        Text = Lang.T("MuMu Link - Android / PC 投屏工具", "MuMu Link - Android / PC Screen Mirroring");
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
        _session.Client.SessionResized += OnSessionResized;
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
            "支持数据线与无线连接，无需 root。",
            "By Hua Miller / MuMu SD\n\n" +
            "Mirror your Android handheld's screen and audio to a PC with low latency,\n" +
            "and control it with your PC keyboard, mouse or gamepad.\n" +
            "Works over USB or Wi-Fi. No root required.");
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
            Text = Lang.T("Android / PC 投屏工具 · v0.1", "Android / PC Screen Mirroring · v0.1"),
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
        // 双击只负责“进入”全屏；全屏里双击不再退出（容易误触），退出请按 Esc 或右键菜单
        _video.DoubleClick += (_, _) => { if (!_fullscreen) ToggleFullscreen(); };
        _video.KeyDown += OnVideoKeyDown;
        _video.KeyUp += OnVideoKeyUp;
        _video.Resize += (_, _) =>
        {
            _session.NotifyRenderSize(_video.ClientSize.Width, _video.ClientSize.Height);
            PlaceHud();
        };

        _hud = new Theme.HudPanel { Parent = _video, Visible = false };
        _hud.BringToFront();

        _status = new StatusStrip
        {
            BackColor = Theme.BarBack,
            ForeColor = Theme.TextDim,
            SizingGrip = false,
            Padding = new Padding(10, 2, 10, 2),
        };
        _stMain = new ToolStripStatusLabel(Lang.T("未连接", "Not connected")) { ForeColor = Theme.Text, Spring = true, TextAlign = ContentAlignment.MiddleLeft };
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
        SetScreenHint(Lang.T("还没有连接掌机", "Not connected yet"),
            Lang.T("插好数据线，点菜单「连接 → 有线连接」。\n已经用过无线的话，点「连接 → 无线连接」就行。",
                   "Plug in the USB cable, then choose Connect → Connect via USB.\nIf Wi-Fi was set up before, choose Connect → Connect over Wi-Fi."));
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

        _miWireless = Item(Lang.T("无线连接", "Connect over Wi-Fi"), async (_, _) => await WirelessOneShotAsync());
        _miWireless.ToolTipText = Lang.T(
            "不用线也能玩。第一次要插着线开通一下，以后只要掌机没重启就不用插了",
            "Stream without a cable. Plug in once to enable it; no cable needed afterwards until the device restarts.");
        root.DropDownItems.Add(_miWireless);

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

        root.DropDownOpening += (_, _) => RefreshDevicesMenuAsync();
    }

    /// <summary>
    /// 有线连接：先查一次有没有插着的设备；没查到就直接把四步摆出来，
    /// 并给“我再查一次”按钮，不让用户自己猜“我做到哪一步了”。
    /// </summary>
    private async Task ConnectWiredAsync()
    {
        if (_connected) { Status(Lang.F("已经连上了（{0}）", "Already connected ({0})", _selectedDevice?.Model ?? "")); return; }

        AdbDevice? usb = await QueryUsbAsync();
        if (usb != null) { await ConnectVia(usb); return; }

        while (true)
        {
            var answer = Notice.Show(this,
                Lang.T(
                "没检测到插着数据线的掌机。请照着下面查一遍：\n\n" +
                "① 用数据线把掌机插到电脑（台式机建议插机箱后面，别走 USB 分线器）；\n" +
                "② 掌机：设置 → 关于本机 → 连点「版本号」7 下 → 回设置打开「开发者选项 → USB 调试」；\n" +
                "③ 插上线后掌机会弹「允许 USB 调试吗？」—— 先勾上「一律允许」，再点允许；\n" +
                "④ 掌机下拉通知栏里，把 USB 用途从「仅充电」改成「传输文件」。\n\n" +
                "弄好了点「我再查一次」；不想弄了点「取消」。",
                "No device found on USB. Please check these steps:\n\n" +
                "1) Connect the device to this PC with a USB cable (on a desktop use a rear port, avoid hubs);\n" +
                "2) On the device: Settings → About device → tap \"Build number\" 7 times → Developer options → USB debugging;\n" +
                "3) When \"Allow USB debugging?\" appears, tick \"Always allow\" and tap Allow;\n" +
                "4) Pull down the notification shade and change USB mode from \"Charging only\" to \"File transfer\".\n\n" +
                "Click \"Check again\" when done, or \"Cancel\" to skip."),
                Lang.T("用数据线连接", "Connect via USB"), MessageBoxButtons.RetryCancel, MessageBoxIcon.Information);
            if (answer != DialogResult.Retry) { Status(Lang.T("未连接", "Not connected")); return; }

            usb = await QueryUsbAsync();
            if (usb != null) { await ConnectVia(usb); return; }
            Status(Lang.T("还是没检测到设备（可点「连接 → 快捷检查」看具体卡在哪）",
                "Still no device found (use Connect → Quick check to see what is wrong)"));
        }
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

    private void BuildPictureMenu()
    {
        var root = Top(Lang.T("画面", "Picture"));

        // 一键设置：只给三个档位（映射到内置预设），不知道选什么就留“均衡”。
        var quick = new ToolStripMenuItem(Lang.T("一键设置", "Quick presets")) { ForeColor = Theme.Text };
        (string Zh, string En, string Preset, string HintZh, string HintEn)[] presets =
        {
            ("画质优先", "Best quality", "高清",
             "画面最清楚（数据量最大）。网络和电脑够好时选它",
             "Sharpest picture (highest bandwidth). Pick when network and PC are fast."),
            ("均衡", "Balanced", "平衡",
             "默认：清楚和流畅都兼顾",
             "Default: good balance of clarity and smoothness."),
            ("速度优先", "Lowest latency", "极限低延迟",
             "反应最快，最跟手（画面质量略低）",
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
            it.Click += (_, _) => SelectPreset(p.Preset);
            _presetItems.Add(it);
            quick.DropDownItems.Add(it);
        }
        root.DropDownItems.Add(quick);

        // 高级设置：画面相关的全部设置都在这个子菜单里（弹窗 + 日常开关）
        var adv = new ToolStripMenuItem(Lang.T("高级设置", "Advanced")) { ForeColor = Theme.Text };
        var enc = Item(Lang.T("画面编码…", "Video encoding…"), (_, _) => OpenSettingsDialog("画面"));
        enc.ToolTipText = Lang.T("码率、帧率、分辨率、方向（改完需重新连接）",
            "Bitrate, frame rate, resolution, orientation (takes effect after reconnecting)");
        adv.DropDownItems.Add(enc);
        var disp = Item(Lang.T("显示效果…", "Display & color…"), (_, _) => OpenSettingsDialog("显示"));
        disp.ToolTipText = Lang.T("色彩范围、铺满方式、垂直同步、亮度、清晰度",
            "Color range, scaling, V-Sync, brightness, sharpness");
        adv.DropDownItems.Add(disp);
        var res = Item(Lang.T("掌机输出分辨率…", "Device output resolution…"), (_, _) => ShowDeviceResolutionDialog());
        res.ToolTipText = Lang.T("改掌机自己的显示分辨率：调高更清晰、调低更流畅，可一键恢复原始",
            "Change the device's own screen resolution: higher = sharper, lower = faster, restorable");
        adv.DropDownItems.Add(res);

        // 投屏屏幕：折叠屏/翻盖机合盖时内屏是熄的，得改投亮着的外屏，否则看到的画面是死的、点不动
        var scr = new ToolStripMenuItem(Lang.T("投屏屏幕", "Mirrored screen")) { ForeColor = Theme.Text };
        scr.ToolTipText = Lang.T("折叠机合盖时自动投外屏、展开时投内屏，也可以指定固定一块",
            "On foldables switch automatically between cover and main screen, or pin one");
        (string Zh, string En, string Val, string TipZh, string TipEn)[] screens =
        {
            ("自动（哪块屏亮就投哪块）", "Auto (follow the lit screen)", "auto",
             "折叠机合盖时自动投外屏，展开时自动投内屏（推荐）",
             "Foldables: cover screen when closed, main screen when opened (recommended)"),
            ("主屏幕（内屏）", "Main screen", "0",
             "固定投主屏幕（大屏）", "Always mirror the main (large) screen"),
            ("外屏（小屏）", "Cover screen", "1",
             "固定投外屏/副屏（小屏）", "Always mirror the cover (small) screen"),
        };
        foreach (var s in screens)
        {
            var it = new ToolStripMenuItem(Lang.T(s.Zh, s.En))
            {
                CheckOnClick = false,
                ForeColor = Theme.Text,
                Tag = s.Val,
                ToolTipText = Lang.T(s.TipZh, s.TipEn),
            };
            it.Click += async (_, _) => await SetScreenTargetAsync(s.Val);
            _screenItems.Add(it);
            scr.DropDownItems.Add(it);
        }
        adv.DropDownItems.Add(scr);
        adv.DropDownItems.Add(new ToolStripSeparator());

        _miFullscreen = Item(Lang.T("全屏", "Fullscreen"), (_, _) => ToggleFullscreen());
        _miFullscreen.ShortcutKeys = Keys.F11;
        adv.DropDownItems.Add(_miFullscreen);

        _miHud = Item(Lang.T("显示实时数据", "Show live stats"), (_, _) =>
        {
            _cfg.Hud = !_cfg.Hud;
            _miHud.Checked = _cfg.Hud;
            _hud.Visible = _cfg.Hud && _connected;
            _cfg.Save();
        });
        _miHud.Checked = _cfg.Hud;
        _miHud.ToolTipText = Lang.T("在画面上叠加帧率、延迟、码率等数据",
            "Overlay FPS, latency, bitrate and more on the picture");
        adv.DropDownItems.Add(_miHud);

        var hudPos = new ToolStripMenuItem(Lang.T("实时数据位置", "Live stats position")) { ForeColor = Theme.Text };
        string[] corners = { Lang.T("左上", "Top left"), Lang.T("右上", "Top right"), Lang.T("左下", "Bottom left"), Lang.T("右下", "Bottom right") };
        for (int i = 0; i < corners.Length; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(corners[i]) { ForeColor = Theme.Text };
            it.Click += (_, _) =>
            {
                _cfg.HudCorner = idx;
                foreach (ToolStripMenuItem x in hudPos.DropDownItems) x.Checked = x == it;
                _cfg.Save();
                PlaceHud();
            };
            hudPos.DropDownItems.Add(it);
        }
        adv.DropDownItems.Add(hudPos);
        _hudPosItems = hudPos;

        adv.DropDownItems.Add(new ToolStripSeparator());

        _miScale = new ToolStripMenuItem(Lang.T("画面怎么铺满", "Scaling")) { ForeColor = Theme.Text };
        _miScale.ToolTipText = Lang.T("画面比窗口小或大时怎么放大缩小", "How the video is fitted into the window");
        string[] names =
        {
            Lang.T("保持比例（两边黑边，不变形）", "Keep aspect ratio (letterbox)"),
            Lang.T("铺满窗口（会拉伸变形）", "Stretch to fill window"),
            Lang.T("1:1 像素（不缩放，最清晰）", "1:1 pixels (no scaling, sharpest)"),
        };
        for (int i = 0; i < names.Length; i++)
        {
            int idx = i;
            var it = new ToolStripMenuItem(names[i]) { CheckOnClick = false, ForeColor = Theme.Text };
            it.Click += (_, _) => SetScaleMode(idx);
            _scaleItems.Add(it);
            _miScale.DropDownItems.Add(it);
        }
        adv.DropDownItems.Add(_miScale);

        _miAutoFit = Item(Lang.T("窗口自动匹配画面比例", "Auto-fit window to picture"), (_, _) =>
        {
            _autoFitWindow = !_autoFitWindow;
            _miAutoFit.Checked = _autoFitWindow;
            _cfg.AutoFitWindow = _autoFitWindow;
            _cfg.Save();
            if (_autoFitWindow) FitWindowToPicture();
        });
        _miAutoFit.Checked = _autoFitWindow;
        _miAutoFit.ToolTipText = Lang.T("让窗口长宽比跟掌机画面一致，去掉黑边",
            "Resizes the window to match the device's aspect ratio and remove black bars");
        adv.DropDownItems.Add(_miAutoFit);

        // 清晰度：不说“锐化/unsharp”，用档位，因为用户只会回答“够不够清楚”。
        var sharp = new ToolStripMenuItem(Lang.T("清晰度", "Sharpness")) { ForeColor = Theme.Text };
        sharp.ToolTipText = Lang.T("觉得画面发虚就往上调，立即生效", "Increase if the picture looks soft (applies instantly)");
        string[] sharpNames =
        {
            Lang.T("关（最柔）", "Off (softest)"),
            Lang.T("柔和", "Soft"),
            Lang.T("标准（推荐）", "Standard (recommended)"),
            Lang.T("清晰", "Sharp"),
            Lang.T("很强", "Strong"),
        };
        for (int i = 0; i < sharpNames.Length; i++)
        {
            float v = SharpLevels[i];
            var it = new ToolStripMenuItem(sharpNames[i]) { CheckOnClick = false, ForeColor = Theme.Text };
            it.Click += (_, _) => SetSharpenLevel(v);
            _sharpItems.Add(it);
            sharp.DropDownItems.Add(it);
        }
        adv.DropDownItems.Add(sharp);

        adv.DropDownItems.Add(new ToolStripSeparator());

        _miPanel = Item(Lang.T("右侧参数面板", "Settings panel"), (_, _) =>
        {
            _settings.Visible = !_settings.Visible;
            _miPanel.Checked = _settings.Visible;
        });
        _miPanel.ToolTipText = Lang.T("在窗口右边展开全部参数，随时调整", "Shows the full settings panel on the right side");
        adv.DropDownItems.Add(_miPanel);

        _miScreenOff = Item(Lang.T("熄灭掌机屏幕（照常投屏）", "Turn device screen off (still streaming)"), async (_, _) =>
        {
            _screenOn = !_screenOn;
            _session.SetScreenPower(_screenOn);
            _miScreenOff.Checked = !_screenOn;
            await Task.CompletedTask;
        });
        _miScreenOff.ToolTipText = Lang.T("让掌机省电，投屏和操作不受影响", "Saves device power; mirroring and controls keep working");
        adv.DropDownItems.Add(_miScreenOff);

        adv.DropDownItems.Add(Item(Lang.T("旋转掌机屏幕 90°", "Rotate device screen 90°"), (_, _) => _session.SendSimple(ControlMsg.TypeRotateDevice)));

        root.DropDownItems.Add(adv);
        root.DropDownItems.Add(Item(Lang.T("快捷检查", "Quick check"), (_, _) => ShowEnvCheck()));
        UpdateSharpChecks();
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
                Status(on ? Lang.T("声音已开，连接后电脑就会出声", "Sound on; audio will play on the PC once connected")
                          : Lang.T("声音已关，连接后声音留在掌机", "Sound off; audio stays on the device when connected"));
                return;
            }
            if (SessionAudioMatches)
            {
                Status(on ? Lang.T("声音已开", "Sound on") : Lang.T("声音已关", "Sound off"));
                return;
            }
            await SwitchAudioAsync(on);
        });
        _miAudio.Checked = _cfg.Current.AudioEnabled;
        _miAudio.ToolTipText = Lang.T("把掌机的声音通过电脑播放（勾上/取消立即切换，画面会闪一下）", "Play the device sound through this PC (toggles immediately; the picture blinks briefly)");
        root.DropDownItems.Add(_miAudio);
        var adv = Item(Lang.T("高级设置…", "Audio settings…"), (_, _) => OpenSettingsDialog("声音"));
        adv.ToolTipText = Lang.T("声音缓冲、延后、音量（立即生效）", "Buffer, delay, volume (applies immediately)");
        root.DropDownItems.Add(adv);
        root.DropDownItems.Add(Item(Lang.T("快捷检查", "Quick check"), (_, _) => ShowEnvCheck()));
    }

    private void BuildAboutMenu()
    {
        var root = Top(Lang.T("关于", "About"));
        root.DropDownItems.Add(Item(Lang.T("帮助", "Help"), (_, _) => Notice.Show(this,
            Lang.T(
            "鼠标：左键按下拖动 = 手指点击/滑动；滚轮 = 滚动\n" +
            "键盘：先点一下画面再按，方向键、字母、数字、Enter、Esc 都会传到掌机\n" +
            "按键设置：关于 → 高级设置 → 按键设置…，可把电脑键盘当手柄用（支持 Xbox 和 Switch 布局）\n" +
            "掌机分辨率：画面 → 高级设置 → 掌机输出分辨率…，可调高更清晰或调低更流畅，能一键恢复原始\n" +
            "投屏屏幕：画面 → 高级设置 → 投屏屏幕，折叠机合盖时自动投外屏、展开投内屏，也可固定选一块\n" +
            "设备按键：菜单最右边的 返回 / 主页 / 多任务（F1 = 返回，F2 = 主页）\n" +
            "全屏：F11 或双击画面进入；全屏时 Esc 退出，右键弹出菜单，鼠标推到屏幕最上方也会浮出菜单（移开 3 秒自动收起）\n" +
            "其他：F3 掌机熄屏，F5 有线连接\n\n" +
            "不知道选什么就点「画面 → 一键设置 → 均衡」。",
            "Mouse: hold left button and drag = tap/swipe; wheel = scroll\n" +
            "Keyboard: click the picture first, then arrow keys, letters, digits, Enter, Esc are sent to the device\n" +
            "Key mapping: About → Advanced → Key mapping… lets the PC keyboard act as a gamepad (Xbox and Switch layouts)\n" +
            "Device resolution: Picture → Advanced → Device output resolution… (higher = sharper, lower = faster, restorable)\n" +
            "Mirrored screen: Picture → Advanced → Mirrored screen (foldables follow the lit screen, cover or main; or pin one)\n" +
            "Device keys: Back / Home / Recents at the right of the menu bar (F1 = Back, F2 = Home)\n" +
            "Fullscreen: F11 or double-click to enter; in fullscreen press Esc to exit, right-click for the menu, or move the mouse to the top edge to reveal it (hides after 3s)\n" +
            "Other: F3 device screen off, F5 connect via USB\n\n" +
            "Not sure what to pick? Use Picture → Quick presets → Balanced."),
            Lang.T("帮助", "Help"), MessageBoxButtons.OK, MessageBoxIcon.Information)));

        // 高级设置：整合原先「高级」菜单和诊断类功能，普通用户不用碰
        var adv = new ToolStripMenuItem(Lang.T("高级设置", "Advanced")) { ForeColor = Theme.Text };
        adv.DropDownItems.Add(Item(Lang.T("操作设置…", "Controls…"), (_, _) => OpenSettingsDialog("操作")));
        var keyMap = Item(Lang.T("按键设置…", "Key mapping…"), (_, _) => ShowKeySettingsDialog());
        keyMap.ToolTipText = Lang.T("把电脑键盘当手柄用：给每个手柄键绑一个键盘按键，支持 Xbox 和 Switch 两种布局",
            "Use the PC keyboard as a gamepad: bind a key to each button, with Xbox or Switch layout");
        adv.DropDownItems.Add(keyMap);
        adv.DropDownItems.Add(Item(Lang.T("掌机行为…", "Device behavior…"), (_, _) => OpenSettingsDialog("设备")));
        adv.DropDownItems.Add(new ToolStripSeparator());

        _miAutoReconnect = Item(Lang.T("拔线重插后自动重连", "Auto-reconnect after replug"), (_, _) =>
        {
            _cfg.AutoReconnect = !_cfg.AutoReconnect;
            _miAutoReconnect.Checked = _cfg.AutoReconnect;
            _cfg.Save();
        });
        _miAutoReconnect.Checked = _cfg.AutoReconnect;
        adv.DropDownItems.Add(_miAutoReconnect);
        adv.DropDownItems.Add(Item(Lang.T("切回仅用数据线", "Switch back to USB only"), async (_, _) => await RestoreUsbAsync()));
        adv.DropDownItems.Add(new ToolStripSeparator());
        // 无线的备用入口：普通用户用不到，给爱折腾的人（包括我自己排障）留着
        adv.DropDownItems.Add(Item(Lang.T("搜索无线掌机", "Discover wireless devices"), async (_, _) => await ConnectByMdnsAsync()));
        adv.DropDownItems.Add(Item(Lang.T("手输 IP 连接…", "Connect by IP…"), async (_, _) => await ConnectOverNetworkAsync()));
        adv.DropDownItems.Add(new ToolStripSeparator());

        // 原先「体检」菜单里的诊断项，归到高级设置
        var test = Item(Lang.T("测延迟和帧率", "Run latency & FPS test"), (_, _) => _ = Task.Run(RunSelfTestAsync));
        test.ToolTipText = Lang.T("在掌机上自动滑动 10 秒并测延迟，报告存到设置文件夹",
            "Swipes on the device for 10 seconds and measures latency; report is saved to the data folder");
        adv.DropDownItems.Add(test);
        adv.DropDownItems.Add(Item(Lang.T("保存当前画面截图", "Save screenshot"), (_, _) => TakeScreenshot()));
        adv.DropDownItems.Add(Item(Lang.T("打开日志文件夹", "Open logs folder"), (_, _) => OpenInExplorer(Path.Combine(AppPaths.DataDir, "logs"))));
        adv.DropDownItems.Add(Item(Lang.T("打开设置文件夹", "Open settings folder"), (_, _) => OpenInExplorer(AppPaths.DataDir)));
        adv.DropDownItems.Add(new ToolStripSeparator());
        adv.DropDownItems.Add(Item(Lang.T("保存当前设置", "Save settings now"), (_, _) => { _cfg.Save(); Status(Lang.T("已保存配置", "Settings saved")); }));
        root.DropDownItems.Add(adv);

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

        root.DropDownItems.Add(Item(Lang.T("关于", "About"), (_, _) => ShowAbout()));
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

    // ---------------- 清晰度 ----------------

    private static readonly float[] SharpLevels = { 0f, 0.2f, 0.35f, 0.6f, 0.8f };

    private void SetSharpenLevel(float v)
    {
        _cfg.Current.Sharpen = v;
        _session.SetSharpen(v);
        _settings.LoadFrom(_cfg.Current);
        _cfg.Save();
        UpdateSharpChecks();
        Status(Lang.F("清晰度已调为 {0}", "Sharpness set to {0}", (int)Math.Round(v * 100)));
    }

    private void UpdateSharpChecks()
    {
        float v = _cfg.Current.Sharpen;
        int best = 0; float bestDiff = float.MaxValue;
        for (int i = 0; i < SharpLevels.Length; i++)
        {
            float d = Math.Abs(SharpLevels[i] - v);
            if (d < bestDiff) { bestDiff = d; best = i; }
        }
        for (int i = 0; i < _sharpItems.Count; i++) _sharpItems[i].Checked = i == best;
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
        if (!_connected) { Status(Lang.T("未连接，按键没有生效", "Not connected; key was not sent")); return; }
        _session.SendKey(ControlMsg.ActionDown, keycode);
        _session.SendKey(ControlMsg.ActionUp, keycode);
    }

    private void SetNavEnabled(bool on)
    {
        _btnBack.Enabled = on;
        _btnHome.Enabled = on;
        _btnRecents.Enabled = on;
        // 置灰时连图标一起变，否则蓝图标会让用户以为还能点
        foreach (var kv in _navGlyphs)
        {
            kv.Key.Image?.Dispose();
            kv.Key.Image = Theme.MakeKeyGlyph(kv.Value, 15, on ? Theme.Accent : Theme.TextDim);
        }
    }

    private void OpenSettingsDialog(string section)
    {
        var dlg = new SettingsDialog(_cfg, section, () =>
        {
            ApplyProfileToControls(_cfg.Current);
            ApplyAllSettings();
            _cfg.Save();
            SyncMenuChecks();
            _ = EnsureAudioMatchesSessionAsync();
        });
        dlg.Show(this);
    }

    private void SetScaleMode(int mode)
    {
        _cfg.Current.ScaleMode = mode;
        UpdateScaleChecks();
        ApplyRenderSettings();
        _settings.LoadFrom(_cfg.Current);
        _cfg.Save();
    }

    private void UpdateScaleChecks()
    {
        for (int i = 0; i < _scaleItems.Count; i++) _scaleItems[i].Checked = i == _cfg.Current.ScaleMode;
    }

    private void SelectPreset(string name)
    {
        var p = _cfg.GetProfile(name);
        _cfg.Current = p;
        foreach (var it in _presetItems) it.Checked = (it.Tag as string) == name;
        ApplyProfileToControls(p);
        ApplyAllSettings();
        SyncMenuChecks();          // 换档后把显示方式/清晰度/声音开关的勾选一起刷过来
        SaveSettings();
        _ = EnsureAudioMatchesSessionAsync();   // 预设改了声音开关也要落到当前会话上
    }

    private void OpenInExplorer(string dir)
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
            _settings.LoadFrom(p);
            _settings._cfgAutoReconnect = _cfg.AutoReconnect;
            _settings.LoadFrom(p);
            UpdateScaleChecks();
            _session.Audio.MaxBufferedMs = p.AudioMaxBufferMs;
            foreach (var it in _presetItems) it.Checked = (it.Tag as string) == p.Name;
        }
        finally { _applyingProfile = false; }
    }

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
    }

    /// <summary>把 PC 手柄直通和键盘当手柄（含布局与键位表）同步到当前会话；没连接时只记设置。</summary>
    private void ApplyGamepadSettings()
    {
        _session.EnableGamepad(_cfg.Current.GamepadEnabled);
        _session.SetKeyGamepad(_cfg.KeyGamepadEnabled, _cfg.GamepadLayout, KeyGamepadConfig.Resolve(_cfg));
    }

    private void ShowKeySettingsDialog()
    {
        _session.ReleaseGamepadKeys();
        using var dlg = new KeyGamepadDialog(_cfg, () =>
        {
            _cfg.Save();
            _session.ReleaseGamepadKeys();
            ApplyGamepadSettings();
        });
        dlg.ShowDialog(this);
        _session.ReleaseGamepadKeys();
        _video.Focus();
    }

    private void ShowDeviceResolutionDialog()
    {
        string? serial = _selectedDevice?.Serial;
        if (string.IsNullOrEmpty(serial)) serial = _session.Client.Serial;
        if (string.IsNullOrEmpty(serial))
        {
            try { serial = _adb.ListDevices().FirstOrDefault(d => d.State == "device")?.Serial; } catch { }
        }
        if (string.IsNullOrEmpty(serial))
        {
            Notice.Show(this,
                Lang.T("改分辨率改的是掌机本身，得先连上掌机。\n\n插好数据线，点「连接 → 有线连接」上来后再试。",
                       "Resolution is a device setting, so the device must be connected first.\n\nPlug in the USB cable, then use Connect → USB to connect."),
                Lang.T("掌机输出分辨率", "Device output resolution"), MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        using var dlg = new DeviceResolutionDialog(_adb, _cfg, serial);
        dlg.ShowDialog(this);
        _video.Focus();
    }

    private void ApplyRenderSettings()
    {
        var p = _cfg.Current;
        _session.RendererSettings(p.VSync ? false : true, p.ScaleMode, p.ColorMode, p.Brightness, p.Contrast, p.Saturation);
        _session.SetSharpen(p.Sharpen);
        _session.SetTearing(p.AllowTearing);
        UpdateScaleChecks();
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
                Lang.T("需要重新连接一次，画面会闪一下（约 2~4 秒）", "Reconnects once; the picture blinks briefly (about 2-4 seconds)"),
                new[] { Lang.T("重新启动投屏服务", "Restarting the streaming service"), Lang.T("打开画面", "Opening the video stream") }, 0);
            await ConnectAsync();
            if (_connected)
            {
                EndBusy();
                Status(on ? Lang.T("已把掌机声音接到电脑", "Device audio is now playing on the PC")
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
    /// <summary>本次启动的命令行屏幕覆盖（--screen），用户在菜单里改过就作废。</summary>
    private string? _screenCliOverride;

    /// <summary>当前生效的投屏屏幕目标："auto" 或固定 display id；命令行 --screen 只本次生效。</summary>
    private string EffectiveScreenTarget =>
        string.IsNullOrWhiteSpace(_screenCliOverride) ? _cfg.ScreenTarget : _screenCliOverride!;

    private void UpdateScreenChecks()
    {
        string cur = EffectiveScreenTarget;
        foreach (var it in _screenItems) it.Checked = string.Equals(it.Tag as string, cur, StringComparison.OrdinalIgnoreCase);
    }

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
        UpdateScreenChecks();
        if (!_connected)
        {
            Status(val == "auto"
                ? Lang.T("投屏屏幕已设为自动（哪块屏亮就投哪块），下次连接生效", "Mirrored screen set to Auto; applies on next connection")
                : Lang.T("已将投屏屏幕保存，下次连接生效", "Mirrored screen saved; applies on next connection"));
            return;
        }
        string? serial = _session.Client.Serial ?? _selectedDevice?.Serial;
        int want = await Task.Run(() => ResolveDisplayId(serial));
        if (_session.Options.DisplayId == want)
        {
            Status(want == 0 ? Lang.T("现在投的就是主屏幕", "Already mirroring the main screen")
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
        if (_switchingScreen || !_connected) return;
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
                Status(did == 0 ? Lang.T("已切到主屏幕", "Now mirroring the main screen")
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

    private void Status(string s) { if (!IsDisposed) _stMain.Text = s; }

    /// <summary>在画面区显示“现在没连上、下一步点哪”，不能只留一张黑屏让人猜。</summary>
    private void SetScreenHint(string title, string lines)
    {
        if (_video == null) return;
        _video.ClearBusy();
        _video.ShowHint = true;
        _video.HintTitle = title;
        _video.HintLines = lines;
        _video.Invalidate();
    }

    private void ClearScreenHint()
    {
        if (_video == null) return;
        _video.ClearBusy();
        _video.ShowHint = false;
        _video.Invalidate();
    }

    /// <summary>没连上时的标准占位提示（断开/连接失败后回到这个）。</summary>
    private void ShowIdleHint()
    {
        SetScreenHint(Lang.T("还没有连接掌机", "Not connected yet"),
            Lang.T("插好数据线，点菜单「连接 → 有线连接」。\n已经用过无线的话，点「连接 → 无线连接」就行。",
                   "Plug in the USB cable, then choose Connect → Connect via USB.\nIf Wi-Fi was set up before, choose Connect → Connect over Wi-Fi."));
    }

    /// <summary>画面区显示正在处理：旋转圈 + 标题 + 当前步骤 + 可选步骤清单/备注 + 已等待秒数。</summary>
    private void BeginBusy(string title, string step, string note = "", string[]? steps = null, int stepIndex = -1)
    {
        if (IsDisposed) return;
        _video.SetBusy(title, step, note, steps, stepIndex);
        Status(step);
    }

    /// <summary>只更新当前步骤（不重置已等待时间）。</summary>
    private void BusyStep(string step, int? stepIndex = null, string? note = null, string? title = null, string[]? steps = null)
    {
        if (IsDisposed) return;
        _video.UpdateBusy(step, stepIndex, note, title, steps);
        Status(step);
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
            Status(Lang.F("adb 不可用：{0}", "adb unavailable: {0}", e.Message));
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
                Status(Lang.F("已选择 {0}", "Selected {0}", dev.Model));
            };
            _deviceItems.Add(it);
            _miDevices.DropDownItems.Add(it);
        }

        // 只有一台（或没设备）时“换一台”毫无意义，直接藏掉，菜单更短
        _miDevices.Visible = list.Count > 1;

        if (list.Count == 0)
        {
            if (!_connected) Status(Lang.T("没有检测到已授权的掌机（可点「连接 → 快捷检查」）", "No authorized device found (try Connect → Quick check)"));
            if (!_connected) _selectedDevice = null;
            return;
        }

        string? want = _cli.Device ?? _cfg.LastDeviceSerial;
        var pick = list.FirstOrDefault(x => x.Serial == want) ?? (_selectedDevice != null && list.Any(x => x.Serial == _selectedDevice.Serial) ? _selectedDevice : list[0]);
        _selectedDevice = pick;
        for (int i = 0; i < list.Count && i < _deviceItems.Count; i++)
            _deviceItems[i].Checked = list[i].Serial == pick.Serial;
        if (!_connected) Status(Lang.F("发现 {0} 台掌机，已选 {1}", "Found {0} device(s), selected {1}", list.Count, pick.Model));
    }

    private async Task ConnectOverNetworkAsync()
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
            Status(Lang.T("无线已连上，但没找到设备，请再试一次", "Wi-Fi connected but device not found; please try again"));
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
            Status(Lang.F("已用无线连接 {0}，现在可以拔线了", "Connected to {0} over Wi-Fi; you can unplug the cable now", _selectedDevice.Model));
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
    private async Task ConnectByMdnsAsync()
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
            Status(Lang.T("无线已连上，但没找到设备，请再点一次「连接 → 无线连接」", "Wi-Fi connected but device not found; try Connect → Connect over Wi-Fi again"));
            return;
        }
        _selectedDevice = tcp;
        // 会话若还绑在数据线/别的设备上，先断，否则后面 ConnectAsync 会直接返回，一拔线就掉
        if (_connected && _session.Client.Serial != _selectedDevice.Serial) Disconnect();
        BusyStep(Lang.T("正在打开画面…", "Opening the video stream…"), openStep >= 0 ? openStep : null);
        await ConnectAsync();
        if (_connected)
            Status(Lang.F("已用无线连接 {0}，现在可以拔线了", "Connected to {0} over Wi-Fi; you can unplug the cable now", _selectedDevice.Model));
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

    private async Task RestoreUsbAsync()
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
        Status(Lang.T("正在切回仅用数据线…", "Switching back to USB only…"));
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
        bool ownBusy = !_video.Busy;
        if (ownBusy)
        {
            BeginBusy(Lang.F("正在连接 {0}…", "Connecting to {0}…", dev.Model),
                Lang.T("正在启动投屏服务…", "Starting the streaming service…"),
                Lang.T("通常 2~5 秒；首次连接稍慢", "Usually 2-5 seconds (first time is slower)"),
                new[] { Lang.T("启动掌机端服务", "Starting device service"), Lang.T("打开画面", "Opening the video stream") }, 0);
        }
        var progress = new Progress<string>(s =>
        {
            if (_video.Busy) BusyStep(s);
            else Status(s);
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
            await Task.Run(() => _session.StartAsync(dev.Serial, opts, _video.Handle, progress)
                                  .WaitAsync(TimeSpan.FromSeconds(60)));
            _connected = true;
            _screenOn = true;
            _cfg.LastDeviceSerial = dev.Serial;
            _cfg.Save();
            Status(Lang.F("已连接 {0}", "Connected to {0}", dev.Model));
            ClearScreenHint();
            _miDisconnect.Enabled = true;      // 菜单项固定叫“断开连接”，不改文字
            _miScreenOff.Checked = false;
            SetNavEnabled(true);
            _hud.Visible = _cfg.Hud;
            _video.Focus();
            _session.NotifyRenderSize(_video.ClientSize.Width, _video.ClientSize.Height);
            ApplyAllSettings();
            StartScreenWatch(dev.Serial);
        }
        catch (Exception e)
        {
            Status(Lang.T("连接失败", "Connection failed"));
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
        }
    }

    private void Disconnect()
    {
        StopScreenWatch();
        _session.Stop();
        _connected = false;
        _miDisconnect.Enabled = false;
        SetNavEnabled(false);
        Status(Lang.T("未连接", "Not connected"));
        SetScreenHint(Lang.T("已断开连接", "Disconnected"),
            Lang.T("想再看画面：插好数据线点「连接 → 有线连接」，\n或点「连接 → 无线连接」。",
                   "To resume: plug in the USB cable and choose Connect → Connect via USB,\nor choose Connect → Connect over Wi-Fi."));
        _hud.Visible = false;
        _video.Invalidate();
    }

    private void OnDisconnected(string? reason)
    {
        if (IsDisposed) return;
        BeginInvoke(async () =>
        {
            StopScreenWatch();
            _connected = false;
            _miDisconnect.Enabled = false;
            SetNavEnabled(false);
            _hud.Visible = false;
            Status(Lang.T("已断开：", "Disconnected: ") + (reason ?? Lang.T("连接中断", "connection lost")));
            SetScreenHint(Lang.T("连接断开了", "Connection lost"),
                Lang.T("掌机可能睡了、线松了，或无线监听已失效。\n插好线点「连接 → 有线连接」重试；\n一直连不上就点「连接 → 快捷检查」。",
                       "The device may have slept, the cable loosened, or the wireless listener stopped.\nPlug in and choose Connect → Connect via USB to retry;\nif it keeps failing, choose Connect → Quick check."));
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

    private void RefreshStats()
    {
        _session.Stats.Sample();
        var s = _session.Stats;
        if (!_connected) return;

        _stFps.Text = $"FPS {s.Fps:F0}";
        _stLat.Text = Lang.F("管线 {0:F1} ms", "Pipeline {0:F1} ms", s.PipelineMs);
        _stRes.Text = $"{_session.Client.FrameWidth}×{_session.Client.FrameHeight}";
        _stBackend.Text = $"{_session.Client.ActiveVideoCodecName} / {_session.DecoderName}";

        if (_cfg.Hud)
        {
            _hud.SetData(s.Fps, s.PipelineMs, s.PipelineMaxMs, s.DecodeMs, s.RenderMs, s.BitrateMbps,
                         s.DroppedPackets, _session.Audio.BufferedMs,
                         _session.Client.FrameWidth, _session.Client.FrameHeight);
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
            Logger.I($"STATS fps={s.Fps:F1} dfps={s.DecodeFps:F1} pipeline={s.PipelineMs:F1}ms peak={s.PipelineMaxMs:F1}ms " +
                     $"decode={s.DecodeMs:F1}ms(dmax={s.DecodeMaxMs:F1}) render={s.RenderMs:F1}ms(rmax={s.RenderMaxMs:F1}) dec={_session.DecoderName} " +
                     $"bitrate={s.BitrateMbps:F2}Mbps drop={s.DroppedPackets} audioBuf={_session.Audio.BufferedMs}ms " +
                     $"audioUnder={_session.Audio.Underruns} res={_session.Client.FrameWidth}x{_session.Client.FrameHeight}" +
                     (pump == null ? "" : $" submit={pump.Submits} present={pump.Presents} skipVis={pump.SkippedInvisible} slow={pump.SlowPresents}"));
        }
    }

    /// <summary>把 HUD 摆到用户选的角落，并避开菜单条遮挡。</summary>
    private void PlaceHud()
    {
        if (_hud == null || _video == null) return;
        const int margin = 10;
        int w = _hud.Width, h = _hud.Height;
        int pw = Math.Max(1, _video.ClientSize.Width);
        int ph = Math.Max(1, _video.ClientSize.Height);
        int x = (_cfg.HudCorner == 1 || _cfg.HudCorner == 3) ? pw - w - margin : margin;
        int y = (_cfg.HudCorner == 2 || _cfg.HudCorner == 3) ? ph - h - margin : margin;
        _hud.Location = new Point(Math.Max(margin, x), Math.Max(margin, y));
    }

    /// <summary>同步菜单上“画面显示方式 / HUD 位置”的勾选。</summary>
    private void SyncMenuChecks()
    {
        UpdateScaleChecks();
        UpdateSharpChecks();
        UpdateScreenChecks();
        if (_miAudio != null) _miAudio.Checked = _cfg.Current.AudioEnabled;
        if (_hudPosItems?.DropDownItems.Count == 4 && _cfg.HudCorner >= 0 && _cfg.HudCorner < 4)
        {
            for (int i = 0; i < 4; i++) if (_hudPosItems.DropDownItems[i] is ToolStripMenuItem mi) mi.Checked = i == _cfg.HudCorner;
        }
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
            _miFullscreen.Checked = true;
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
            _miFullscreen.Checked = false;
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

    private void TakeScreenshot()
    {
        if (!_connected || _selectedDevice == null) { Status(Lang.T("未连接，无法截图", "Not connected; cannot take screenshot")); return; }
        try
        {
            string dir = Path.Combine(AppPaths.DataDir, "shots");
            Directory.CreateDirectory(dir);
            string local = Path.Combine(dir, $"shot-{DateTime.Now:yyyyMMdd-HHmmss}.png");
            var r = _adb.Shell(_selectedDevice.Serial, "screencap -p /sdcard/mumulink_shot.png", 15000);
            if (!r.Ok) { Status(Lang.T("截图失败", "Screenshot failed")); return; }
            var pull = _adb.Run($"-s {_selectedDevice.Serial} pull /sdcard/mumulink_shot.png \"{local}\"", 20000);
            _adb.Shell(_selectedDevice.Serial, "rm -f /sdcard/mumulink_shot.png", 8000);
            Status(pull.Ok ? Lang.F("截图已保存：{0}", "Screenshot saved: {0}", local) : Lang.T("截图拉取失败", "Failed to copy screenshot"));
        }
        catch (Exception e) { Logger.E("截图异常", e); Status(Lang.T("截图异常", "Screenshot error")); }
    }

    private async Task RunSelfTestAsync()
    {
        var report = new System.Text.StringBuilder();
        void Log(string line) { report.AppendLine(line); Logger.I("SELFTEST " + line); }

        try
        {
            await Task.Delay(2500);
            Log($"设备={_session.Client.DeviceName} 分辨率={_session.Client.FrameWidth}x{_session.Client.FrameHeight} 编码={_session.Client.ActiveVideoCodecName}");

            var sw = Stopwatch.StartNew();
            long frames0 = _session.Stats.TotalFrames;
            int w = Math.Max(2, _session.Client.FrameWidth), h = Math.Max(2, _session.Client.FrameHeight);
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
            if (!IsDisposed) BeginInvoke(() => Status(Lang.F("自检完成：{0}", "Self-test finished: {0}", path)));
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
        if (e.KeyCode == Keys.F1) { _session.SendKey(ControlMsg.ActionDown, AndroidKey.Back); return; }
        if (e.KeyCode == Keys.F2) { _session.SendKey(ControlMsg.ActionDown, AndroidKey.Home); return; }
        if (e.KeyCode == Keys.F3) { _session.SetScreenPower(_screenOn = !_screenOn); return; }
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
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        try { SaveSettings(); } catch { }
        try { _uiTimer.Stop(); _session.Dispose(); } catch { }
        try { _videoCtx?.Dispose(); _videoCtx = null; } catch { }
        base.OnFormClosing(e);
    }
}
