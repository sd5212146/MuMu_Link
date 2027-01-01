namespace MuMuLink.App;

/// <summary>
/// 画面 → 高级设置…：一个弹窗（两列并排）装下原先「高级设置」二级菜单的全部功能。
/// 左列：画面 + 显示（SettingsPanel 现成的分组）；右列：窗口与浮层 + 投屏与掌机。
/// 两列各自只出现一次同类设置，不重复。
/// </summary>
internal sealed class PictureAdvancedDialog : SettingsForm
{
    public PictureAdvancedDialog(MainForm main) : base( 
        Lang.T("画面高级设置", "Picture advanced settings"),
        Lang.T("画面编码、显示效果、投屏屏幕和其他画面选项都在这里（编码相关改完要重新连接才生效）。",
               "Video encoding, display, mirrored screen and other picture options (encoding changes apply after reconnecting)."),
        2)
    {
        var cfg = main.Config;

        // ---- 左列：画面 + 显示 ----
        View.Build("画面", "显示");
        View.LoadFrom(cfg.Current);
        View.Changed += () => main.ApplyFromSettingsDialog(View);

        // ---- 右列：帧生成（补帧，在 PC 上做）/ 窗口与浮层 / 投屏与掌机 ----
        var right = Col(1);

        var sFg = right.AddSection(Lang.T("帧生成（补帧，在电脑上做）", "Frame generation (on the PC)"));
        bool fgSync = false;
        var fgCheck = right.AddExtraCheck(sFg, Lang.T("开启帧生成", "Enable frame generation"),
            main.LsfgEnabled, v => { if (!fgSync) main.SetLsfgEnabled(v, this); },
            Lang.T("在电脑上把两张画面之间插上中间帧，让 30~40 帧的游戏更顺（开启后延迟会稍微增加一点）。下面三选一：小黄鸭 / 帧混合（默认）/ 内置光流。",
                   "Generates in-between frames on the PC so 30-40 fps games look smoother (adds a little latency). Pick one of three engines below: Lossless Scaling / frame blend (default) / built-in optical flow."));
        var fgStatus = right.AddExtraStatus(sFg, Lang.T("当前状态", "Status"), "",
            Lang.T("实时显示补帧到底用没用上：未开启 / 找不到小黄鸭的 Lossless.dll / 已开启但连上才生效 / 正在使用哪个方案和模式。",
                   "Shows whether frame generation is really active: off / Lossless.dll missing / on but waiting for connection / which engine and mode is in use."));
        string[] fgModeItems =
        {
            Lang.T("小黄鸭（Lossless.dll，需自备）", "Lossless Scaling (Lossless.dll, bring your own)"),
            Lang.T("帧混合（默认，最省、不会破面）", "Frame blend (default: cheapest, no tearing)"),
            Lang.T("内置光流（不用小黄鸭）", "Built-in optical flow (no Lossless.dll)"),
        };
        // 下拉里的顺序 = 下面小标题的分组顺序：0=小黄鸭 / 1=帧混合 / 2=内置光流
        int FgIndex(string mode) => mode == "blend" ? 1 : mode == "builtin" ? 2 : 0;
        var fgModeCombo = right.AddExtraCombo(sFg, Lang.T("补帧方案", "Engine"), fgModeItems,
            FgIndex(main.LsfgMode),
            i => { if (!fgSync) main.SetLsfgMode(i switch { 1 => "blend", 2 => "builtin", _ => "lossless" }); },
            Lang.T("小黄鸭：执行你自备的 Lossless.dll，画质最好，但这个文件程序不附带，要自己导入；帧混合：只把前后两帧淡入淡出，不算运动，所以几乎不耗显卡、永远不会破面，代价是快动作有重影（默认档，动画类内容、大屏看片反而最耐看）；内置光流：程序自带、不用找 DLL，边缘最实，但快速动画偶尔会破面。选定方案后只看对应那一组的设置就行。",
                   "Lossless Scaling: runs your own Lossless.dll for the best quality, but that file is not bundled - import it yourself; Frame blend: cross-fades the two frames with no motion search, so it costs almost nothing and can never tear - the trade-off is ghosting on fast motion (default, and often the nicest look for animated content and video); Built-in optical flow: bundled, no DLL, crispest edges but can tear on fast animation. Once an engine is picked, only the matching group below matters."));

        // ---- 三种方案的设置分块摆放：每块一条小标题、块与块之间留空，不相关的项不再平铺混在一起 ----
        right.AddGroupHead(sFg,
            Lang.T("① 小黄鸭·需自备 DLL", "① Lossless Scaling - bring your DLL"),
            Lang.T("只有「补帧方案」选了小黄鸭才用下面两项；Lossless.dll 在 Lossless Scaling 安装目录里，程序不附带。",
                   "The two rows below apply only when the engine above is Lossless Scaling; Lossless.dll comes with a Lossless Scaling installation and is not bundled."));
        // 小黄鸭档位：performance 换廉价着色器变体 + 中间图减半，更省显卡也更跟手（仅对小黄鸭生效）
        string[] fgQualItems =
        {
            Lang.T("画质档（运动更稳）", "Quality (steadier motion)"),
            Lang.T("性能档（更省显卡、更跟手）", "Performance (lighter, snappier)"),
        };
        right.AddExtraCombo(sFg, Lang.T("档位", "Tier"), fgQualItems,
            main.LsfgPerformance ? 1 : 0, i => main.SetLsfgPerformance(i == 1),
            Lang.T("「性能」档换用更便宜的着色器并把中间图数量减半，显卡占用和补帧新增的延迟都会降下来；快速运动时画面破碎会比「画质」档多一点。默认最低风险最高画质「画质」档。只对小黄鸭方案有效，其他两档不受影响；觉得延迟大或显卡吃紧再选性能档。",
                   "Performance uses cheaper shader variants and halves the intermediate buffers, cutting GPU load and the latency frame generation adds, at the cost of slightly more break-up in fast motion. Default is Quality (highest quality). Only affects the Lossless engine - pick Performance when latency or GPU load matters."));
        // 导入小黄鸭 DLL：紧跟在档位后面，选到这一组就能看见
        var dllBtn = Theme.MakeButton(Lang.T("导入 Lossless.dll…", "Import Lossless.dll…"), 170);
        dllBtn.Click += (_, _) => main.PickLsfgDll(this);
        right.AddActionRow(sFg, Lang.T("DLL 文件", "DLL file"), dllBtn,
            Lang.T("点按钮导入你自己电脑上 Lossless Scaling（小黄鸭）安装目录里的 Lossless.dll；导入后会自动把方案切到小黄鸭。留空时程序也会自动在程序目录和开发目录里找。",
                   "Click to import the Lossless.dll from your own Lossless Scaling installation; importing also switches the engine to Lossless Scaling. When empty the app looks in its own folder and the DEV folder."));

        right.AddGroupHead(sFg,
            Lang.T("② 帧混合（默认）· 无专属项", "② Frame blend (default) - no options"),
            Lang.T("它只把前后两帧淡入淡出，不算运动，所以没有画质档位可调，用下面「通用」里的帧率设置就行。",
                   "It only cross-fades the two frames, so there is nothing to tune here - the shared frame-rate settings below are enough."));

        right.AddGroupHead(sFg,
            Lang.T("③ 内置光流·不用 DLL", "③ Built-in optical flow - no DLL needed"),
            Lang.T("只有「补帧方案」选了内置光流才用下面这项；程序自己算运动矢量，不需要任何外部文件。",
                   "The row below applies only when the engine above is built-in optical flow; it computes motion itself and needs no external files."));
        // 内置方案的光流精度：格子越小马赛克越细，但计算量涨得多（仅对内置生效，小黄鸭档改了也没影响）
        string[] fgFlowItems =
        {
            Lang.T("标准（更省显卡）", "Standard (lighter)"),
            Lang.T("精细（更细腻，更吃显卡）", "Fine (sharper, heavier)"),
        };
        right.AddExtraCombo(sFg, Lang.T("光流精度", "Flow precision"), fgFlowItems,
            main.LsfgFlowScale == 2 ? 1 : 0, i => main.SetLsfgFlowScale(i == 1 ? 2 : 4),
            Lang.T("内置补帧把画面切成小格子逐格估计运动，格子太大会看出马赛克状的方块。「精细」把格子边长减半，方块更不明显，快速运动也更准（约多花 6 倍显卡）；默认最高画质「精细」。两个档位都已经做了矢量平滑（中值滤波 + 高斯平滑 + 双线性过渡）与双向流置信度回退。",
                   "Built-in frame gen estimates motion per small cell; big cells show a blocky mosaic. Fine halves the cell size - much less visible blocking and better motion, at roughly 6x the GPU cost; default is Fine (highest quality). Both modes use vector smoothing (median + gaussian + bilinear) and bidirectional confidence fallback."));

        right.AddGroupHead(sFg,
            Lang.T("通用 · 三种方案都生效", "Shared - all three engines"),
            Lang.T("不管选哪个补帧方案，补到多少帧都由这两项决定。",
                   "Whichever engine you pick, these two decide how many frames come out."));
        string[] fpsItems =
        {
            Lang.T("无上限（按倍率）", "Unlimited (by multiplier)"),
            Lang.T("60 帧", "60 fps"), Lang.T("90 帧", "90 fps"), Lang.T("120 帧", "120 fps"),
        };
        int fpsIdx = main.LsfgTargetFps switch { 60 => 1, 90 => 2, 120 => 3, _ => 0 };
        right.AddExtraCombo(sFg, Lang.T("目标帧率", "Target frame rate"), fpsItems, fpsIdx,
            i => main.SetLsfgTargetFps(i switch { 1 => 60, 2 => 90, 3 => 120, _ => 0 }),
            Lang.T("补到这么多帧就不再往上补，电脑屏幕 60Hz 选 60 就够，120Hz 可以选 120；选「无上限」就按下面的倍率一直补。",
                   "Stops adding frames once this rate is reached; match your monitor's refresh rate. Unlimited follows the multiplier below."));
        string[] mulItems = { "2x", "3x", "4x" };
        right.AddExtraCombo(sFg, Lang.T("补帧倍率", "Multiplier"), mulItems,
            Math.Clamp(main.LsfgGeneratedFrames, 1, 3) - 1, i => main.SetLsfgFrames(i + 1),
            Lang.T("「无上限」时的输出倍率（2x=源帧数乘二）；目标帧率模式下是最多能补到几倍。倍率越高越吃显卡。",
                   "Output multiplier when unlimited (2x = double the source rate); in target mode it caps how many frames may be added. Higher costs more GPU."));

        // 状态文字实时刷新（连接状态、补帧是否真的跑起来变了都要看得见）
        CheckBox? hudCheck = null;
        void RefreshFgStatus()
        {
            // 菜单或别处改了开关/方案时，勾选框与下拉也跟着变
            if (fgCheck.Checked != main.LsfgEnabled)
            {
                fgSync = true;
                fgCheck.Checked = main.LsfgEnabled;
                fgSync = false;
            }
            int wantMode = FgIndex(main.LsfgMode);
            if (fgModeCombo.SelectedIndex != wantMode)
            {
                fgSync = true;
                fgModeCombo.SelectedIndex = wantMode;
                fgSync = false;
            }
            // 从「画面」菜单根开关切了实时数据，弹窗里的勾也要跟上
            if (hudCheck != null && hudCheck.Checked != main.HudOn) hudCheck.Checked = main.HudOn;
            var (txt, color) = main.LsfgStatus();
            fgStatus.Text = txt;
            fgStatus.ForeColor = color;
        }
        RefreshFgStatus();
        var fgTimer = new System.Windows.Forms.Timer { Interval = 700 };
        fgTimer.Tick += (_, _) => RefreshFgStatus();
        fgTimer.Start();
        FormClosed += (_, _) => { fgTimer.Stop(); fgTimer.Dispose(); };

        var s3 = right.AddSection(Lang.T("窗口与浮层", "Window & overlays"));
        right.AddExtraCheck(s3, Lang.T("窗口自动贴合画面", "Auto-fit window to picture"),
            main.AutoFitWindowOn, v => main.AutoFitWindowOn = v,
            Lang.T("让窗口长宽比跟掌机画面一致，去掉黑边。", "Resizes the window to match the device's aspect ratio and remove black bars."));
        right.AddExtraCheck(s3, Lang.T("显示右侧参数面板", "Show settings panel"),
            main.SidePanelVisible, v => main.SidePanelVisible = v,
            Lang.T("在窗口右边展开全部参数，随时调整。", "Shows the full settings panel on the right side."));
        hudCheck = right.AddExtraCheck(s3, Lang.T("显示实时数据", "Show live stats"),
            main.HudOn, v => main.HudOn = v,
            Lang.T("在画面上叠加帧率、延迟、码率等数据。", "Overlay FPS, latency, bitrate and more on the picture."));
        string[] corners =
        {
            Lang.T("左上", "Top left"), Lang.T("右上", "Top right"),
            Lang.T("左下", "Bottom left"), Lang.T("右下", "Bottom right"),
        };
        right.AddExtraCombo(s3, Lang.T("实时数据位置", "Live stats position"), corners,
            Math.Clamp(main.HudCorner, 0, 3), i => main.HudCorner = i,
            Lang.T("实时数据叠在画面的哪个角落。", "Which corner the live stats overlay sits in."));
        var fullBtn = Theme.MakeButton(Lang.T("进入全屏（F11）", "Enter fullscreen (F11)"), 150);
        fullBtn.Click += (_, _) =>
        {
            AfterClose = main.ToggleFullscreenFromDialog;
            Close();
        };
        right.AddActionRow(s3, Lang.T("全屏", "Fullscreen"), fullBtn,
            Lang.T("铺满整个屏幕看画面；全屏时按 Esc 退出。", "Fill the screen with the picture; press Esc to exit."));

        var s4 = right.AddSection(Lang.T("投屏与掌机", "Casting & device"));
        string[] screens =
        {
            Lang.T("自动（哪块屏亮就投哪块）", "Auto (follow the lit screen)"),
            Lang.T("主屏幕（内屏）", "Main screen"),
            Lang.T("外屏（小屏）", "Cover screen"),
        };
        int screenIdx = main.ScreenTarget switch { "0" => 1, "1" => 2, _ => 0 };
        right.AddExtraCombo(s4, Lang.T("投屏屏幕", "Mirrored screen"), screens, screenIdx,
            i => main.SetScreenTarget(i switch { 1 => "0", 2 => "1", _ => "auto" }),
            Lang.T("折叠机合盖时自动投外屏、展开时投内屏，也可以固定投某一块。",
                   "On foldables switch automatically between cover and main screen, or pin one."));
        var resBtn = Theme.MakeButton(Lang.T("掌机输出分辨率…", "Device output resolution…"), 170);
        resBtn.Click += (_, _) => main.ShowDeviceResolutionDialog(this);
        right.AddActionRow(s4, Lang.T("掌机分辨率", "Device resolution"), resBtn,
            Lang.T("改掌机自己的显示分辨率：调高更清晰、调低更流畅，可一键恢复原始。",
                   "Change the device's own screen resolution: higher = sharper, lower = faster, restorable."));
        right.AddExtraCheck(s4, Lang.T("熄灭掌机屏幕", "Turn device screen off"),
            !main.DeviceScreenOn, v => main.DeviceScreenOn = !v,
            Lang.T("让掌机省电，投屏和操作不受影响。", "Saves device power; mirroring and controls keep working."));
        var rotBtn = Theme.MakeButton(Lang.T("旋转 90°", "Rotate 90°"), 120);
        rotBtn.Click += (_, _) => main.RotateDeviceScreen();
        right.AddActionRow(s4, Lang.T("旋转掌机屏幕", "Rotate device screen"), rotBtn,
            Lang.T("把掌机屏幕内容旋转 90 度（部分游戏强制横屏时用）。",
                   "Rotates the device screen by 90 degrees (useful for games forcing landscape)."));

        FinishLayout();
    }
}

/// <summary>
/// 关于 → 其他设置…：一个弹窗（两列并排）装下原先「关于 → 高级设置」二级菜单的全部内容。
/// 左列：操作 / 按键；右列：掌机行为 / 工具与文件。
/// 需要连接或弹提示的工具项会先关掉本窗口再执行，避免提示框被挡在弹窗后面。
/// </summary>
internal sealed class OtherSettingsDialog : SettingsForm
{
    public OtherSettingsDialog(MainForm main) : base(
        Lang.T("其他设置", "Other settings"),
        Lang.T("操作方式、按键设置、掌机行为和排查工具都在这里；点了需要连接或弹提示的项目会自动关掉本窗口。",
               "Controls, key mapping, device behavior and troubleshooting tools live here; items that connect or show dialogs will close this window first."),
        2)
    {
        var cfg = main.Config;

        // ---- 左列：操作 + 按键 ----
        View.Build("操作");
        View.LoadFrom(cfg.Current);
        View.Changed += () => main.ApplyFromSettingsDialog(View);

        var sKey = View.AddSection(Lang.T("按键", "Key mapping"));
        var keyBtn = Theme.MakeButton(Lang.T("按键设置…", "Key mapping…"), 150);
        keyBtn.Click += (_, _) => main.ShowKeySettingsDialog(this);
        View.AddActionRow(sKey, Lang.T("电脑键盘当手柄", "PC keyboard as gamepad"), keyBtn,
            Lang.T("把电脑键盘当手柄用：给每个手柄键绑一个键盘按键，支持 Xbox 和 Switch 两种布局。",
                   "Use the PC keyboard as a gamepad: bind a key to each button, with Xbox or Switch layout."));

        // ---- 右列：掌机行为 + 工具与文件 ----
        var right = Col(1);
        right._cfgAutoReconnect = cfg.AutoReconnect;
        right.Build("设备");
        right.LoadFrom(cfg.Current);
        right.Changed += () => main.ApplyFromSettingsDialog(right);

        var sTool = right.AddSection(Lang.T("工具与文件", "Tools & files"));
        AddAction(right, sTool, Lang.T("测延迟和帧率", "Latency & FPS test"),
            Lang.T("开始测试", "Run test"), () => _ = Task.Run(main.RunSelfTestAsync),
            Lang.T("在掌机上自动滑动 10 秒并测延迟，报告存到设置文件夹。",
                   "Swipes on the device for 10 seconds and measures latency; report is saved to the data folder."));
        AddAction(right, sTool, Lang.T("保存当前画面截图", "Save screenshot"),
            Lang.T("截图", "Capture"), main.TakeScreenshot,
            Lang.T("把掌机当前画面存成图片，放到设置文件夹的 shots 里。",
                   "Save the current device picture into the shots folder in the data folder."));
        AddAction(right, sTool, Lang.T("日志文件夹", "Logs folder"),
            Lang.T("打开", "Open"), () => main.OpenInExplorer(Path.Combine(MuMuLink.Core.Utils.AppPaths.DataDir, "logs")),
            Lang.T("排障用：里面是运行日志。", "For troubleshooting: contains the runtime logs."));
        AddAction(right, sTool, Lang.T("设置文件夹", "Settings folder"),
            Lang.T("打开", "Open"), () => main.OpenInExplorer(MuMuLink.Core.Utils.AppPaths.DataDir),
            Lang.T("配置文件、截图、自检报告都存在这里。", "Config file, screenshots and test reports are stored here."));
        AddAction(right, sTool, Lang.T("当前设置", "Current settings"),
            Lang.T("立即保存", "Save now"), () => { cfg.Save(); main.ShowStatus(Lang.T("已保存配置", "Settings saved")); },
            Lang.T("马上把当前设置写入 config.json（平时改完也会自动保存）。",
                   "Write the current settings to config.json now (they are also saved automatically)."));

        FinishLayout();
    }

    private void AddAction(SettingsPanel panel, TableLayoutPanel t, string label, string buttonText, Action action, string tip)
    {
        var b = Theme.MakeButton(buttonText, 118);
        b.Click += (_, _) =>
        {
            AfterClose = action;
            Close();
        };
        panel.AddActionRow(t, label, b, tip);
    }
}
