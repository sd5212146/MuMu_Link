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

        // ---- 右列：窗口与浮层 / 投屏与掌机 ----
        var right = Col(1);

        var s3 = right.AddSection(Lang.T("窗口与浮层", "Window & overlays"));
        right.AddExtraCheck(s3, Lang.T("窗口自动贴合画面", "Auto-fit window to picture"),
            main.AutoFitWindowOn, v => main.AutoFitWindowOn = v,
            Lang.T("让窗口长宽比跟掌机画面一致，去掉黑边。", "Resizes the window to match the device's aspect ratio and remove black bars."));
        right.AddExtraCheck(s3, Lang.T("显示右侧参数面板", "Show settings panel"),
            main.SidePanelVisible, v => main.SidePanelVisible = v,
            Lang.T("在窗口右边展开全部参数，随时调整。", "Shows the full settings panel on the right side."));
        right.AddExtraCheck(s3, Lang.T("显示实时数据", "Show live stats"),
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
