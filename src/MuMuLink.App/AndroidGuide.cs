using System.Drawing.Drawing2D;

namespace MuMuLink.App;

/// <summary>安卓图文指导：有线（USB）或连接安卓 TV（先给掌机初始化无线调试）。</summary>
internal enum AndroidGuideMode { Wired, Tv }

/// <summary>
/// 安卓掌机图文教程本体（内嵌在「有线/无线连接」弹窗上半部分）：
/// 进度条 + 左边示意图右边看字 + 提示框 + 底部「上一步 / 下一步」。
/// 和「连接 Switch」的 SwitchGuideView 同一套自绘风格，但去掉了防火墙逻辑，
/// 左侧标签是「掌机端 / 电脑端」。宽度固定 852，高度取所有步骤里最高的一步（翻页不跳动），
/// 所有文字按当前字体实测换行高度（高 DPI 不截断）。
/// </summary>
internal sealed class AndroidGuideView : Panel
{
    private sealed record Step(GuideArtKind Art, string TitleZh, string TitleEn,
        string BodyZh, string BodyEn, string TipZh = "", string TipEn = "");

    // 前 3 步是掌机端，后 2 步是电脑端
    private const int DeviceStepCount = 3;

    private static readonly Step[] WiredSteps =
    {
        new(GuideArtKind.UsbCable,
            "用数据线把掌机连到电脑", "Connect the device to the PC with a USB cable",
            "用一根数据线把掌机插到电脑（不是只能充电的那种线）。\n台式机建议插机箱后面的 USB 口，别走 USB 分线器。",
            "Plug the device into this PC with a data cable (not a charge-only one).\nOn a desktop use a rear USB port and avoid hubs.",
            "插上后如果没反应，下拉掌机通知栏，把 USB 用途从「仅充电」改成「传输文件」。",
            "If nothing happens after plugging in, pull down the notification shade and change USB mode from \"Charging only\" to \"File transfer\"."),
        new(GuideArtKind.DevOptions,
            "打开「开发者选项 → USB 调试」", "Open Developer options → USB debugging",
            "① 设置 → 关于本机 → 连点「版本号」7 下，解锁开发者选项；\n② 回设置打开「开发者选项 → USB 调试」。",
            "1) Settings → About device → tap \"Build number\" 7 times to unlock Developer options;\n2) Back in Settings, open Developer options → USB debugging.",
            "不同菜单位置略有差别，找不到就在设置顶部的搜索框里搜「USB 调试」。",
            "Menus differ a bit per brand — if you can't find it, search \"USB debugging\" in the search box at the top of Settings."),
        new(GuideArtKind.AllowUsbDebug,
            "掌机弹窗点「允许」", "Tap Allow on the device prompt",
            "插上线后掌机会弹「允许 USB 调试吗？」。\n先勾上「一律允许使用这台计算机」，再点「允许」。",
            "Once plugged in the device shows \"Allow USB debugging?\".\nTick \"Always allow from this computer\", then tap Allow.",
            "没弹窗？拔了线重插一次就会再弹；还是不行就换根线或换个 USB 口。",
            "No prompt? Unplug and plug back in to trigger it again; if it still fails, try another cable or USB port."),
        new(GuideArtKind.PcConnectGeneric,
            "在列表里选掌机，点「连接」", "Pick the device in the list, then click Connect",
            "弹窗下半部分会列出插着的掌机。\n点一下选中，再点右下角蓝色的「连接」（直接双击也行）。",
            "The lower half lists the devices plugged in.\nClick one to select it, then click the blue \"Connect\" button at bottom right (or just double-click it)."),
        new(GuideArtKind.AndroidConnected,
            "连上了", "Connected",
            "看到画面、能听到声音就成功了，鼠标键盘直接操作掌机。\nF11 或双击画面进全屏。",
            "Once you see the picture and hear sound you are done — mouse and keyboard drive the device.\nPress F11 or double-click the picture for fullscreen.",
            "下次直接点「连接 → 有线连接」选设备就行，不用再翻教程。",
            "Next time just choose Connect → Connect via USB and pick the device — no need to read this again."),
    };

    private static readonly Step[] TvSteps =
    {
        new(GuideArtKind.UsbCable,
            "先用电脑帮掌机开一次无线调试", "Enable wireless debugging once via the PC",
            "拿一根能传数据的数据线，把掌机插到电脑上。\n点下面的「用数据线开通无线调试」，成功后拔掉数据线：掌机会一直开着无线调试，直到掌机重启。",
            "Plug the device into this PC with a data cable (not a charge-only one).\nClick \"Enable wireless debugging over USB\" below, then unplug: the device keeps wireless debugging on until it restarts.",
            "没有电脑？在掌机上打开 设置 → 开发者选项 → 无线调试 / 无线 ADB 开关（各品牌名字不一样）。",
            "No PC? Open Settings → Developer options → Wireless debugging on the device instead (the name differs per brand)."),
        new(GuideArtKind.DevOptions,
            "打开「开发者选项 → USB 调试」", "Open Developer options → USB debugging",
            "① 设置 → 关于本机 → 连点「版本号」7 下；\n② 回设置打开「开发者选项 → USB 调试」（开通无线调试也要靠它）。",
            "1) Settings → About device → tap \"Build number\" 7 times;\n2) Back in Settings, open Developer options → USB debugging (enabling wireless debugging relies on it).",
            "不同菜单位置略有差别，找不到就在设置顶部的搜索框里搜「USB 调试」。",
            "Menus differ a bit per brand — if you can't find it, search \"USB debugging\" in the search box at the top of Settings."),
        new(GuideArtKind.WirelessDebug,
            "电视和掌机连同一个 Wi-Fi", "Put the TV and the device on the same Wi-Fi",
            "电视上的 MuMuLink 接收端 App 要和掌机连同一个路由器（掌机用 5G Wi-Fi 更稳）。\n开通完会看到掌机地址，一般长这样：192.168.0.x。",
            "The MuMuLink Receiver app on the TV and the device must join the same router (5 GHz is steadier for the device).\nAfter enabling you'll see the device address, usually 192.168.0.x.",
            "电脑别开 VPN；路由器别开「访客网络 / 客户端隔离」，否则电视找不到掌机。",
            "Don't use a VPN on the PC; avoid guest network / client isolation on the router, or the TV can't find the device."),
        new(GuideArtKind.TvPick,
            "电视上打开 MuMuLink 接收端，点一下掌机", "Open MuMuLink Receiver on the TV and tap the device",
            "电视装好「MuMuLink 接收端」App 并打开：列表每 4 秒自动刷新，出现 192.168.0.x 就是掌机。\n用遥控器或鼠标点一下选中，再点右下角「连接」。",
            "Install and open the MuMuLink Receiver app on the TV: the list refreshes every 4 seconds and shows the device as 192.168.0.x.\nSelect it with the remote or mouse, then click Connect at bottom right.",
            "一直没出现？在电视的「掌机地址」里照着电脑显示的地址填好（前两段已填 192.168），再点「连接」。",
            "Never shows up? Fill the address shown on the PC into the TV's \"device address\" boxes (192.168 are pre-filled), then click Connect."),
        new(GuideArtKind.AllowUsbDebug,
            "电视第一次连接时，在掌机上点「允许」", "Tap Allow on the device the first time the TV connects",
            "掌机会弹出「允许 USB 调试吗？」：先勾上「一律允许使用这台计算机」，再点「允许」。以后自动记住，不用再点。",
            "The device shows \"Allow USB debugging?\".\nTick \"Always allow from this computer\", then tap Allow. It is remembered afterwards.",
            "没弹窗？看看掌机是不是锁屏了；或到 开发者选项 → 撤销 USB 调试授权 后重新连一次。",
            "No prompt? Check whether the device is locked; or revoke USB debugging authorisations in Developer options and connect again."),
        new(GuideArtKind.AndroidConnected,
            "开始游玩", "Start playing",
            "掌机的画面和声音就到电视上了，以后不用电脑也不用数据线。\n在电视上点一下屏幕或按遥控器 OK 可以显示 / 隐藏性能角标。",
            "The device's picture and sound now show on the TV — no PC or cable needed any more.\nClick the screen or press OK on the remote to toggle the stats overlay.",
            "掌机重启后无线调试会关掉：到时用电脑再点一次「用数据线开通无线调试」就行。",
            "After a device restart wireless debugging turns off: plug in once and click \"Enable wireless debugging over USB\" again."),
    };

    public const int ContentW = 852;
    private const int ArtW = 430, ArtH = 264, TextGap = 22;
    private const int TextW = ContentW - ArtW - TextGap;  // 400
    private const int TextX = ArtW + TextGap;             // 452

    private readonly Font _titleFont;
    private readonly StepRail _rail;
    private readonly GuideArt _art;
    private readonly Label _stepTitle, _stepBody;
    private readonly TipBox _tipBox;
    private readonly Button _btnPrev, _btnNext;
    private readonly int _bodyTop;
    private readonly string _nextText, _lastText;
    private readonly string? _doneText;
    private readonly Step[] _steps;

    private int _idx;

    /// <summary>最后一步点主按钮（只有构造时传了完成文案才会触发）。</summary>
    public event Action? Completed;

    public Button PrimaryButton => _btnNext;

    private static int MeasureH(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(Math.Max(48, width), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;

    private static string T(string zh, string en) => Lang.T(zh, en);

    public AndroidGuideView(AndroidGuideMode mode, string? doneText = null)
    {
        _doneText = doneText;
        bool tv = mode == AndroidGuideMode.Tv;
        _steps = tv ? TvSteps : WiredSteps;
        BackColor = Theme.WindowBack;
        Font = Theme.UiFont;

        _titleFont = new Font(Theme.UiFont.FontFamily, 13.5f, FontStyle.Bold);

        _rail = new StepRail
        {
            Width = ContentW, Total = _steps.Length, DeviceCount = 3, Location = new Point(0, 0),
            Sides = tv ? new[] { true, true, false, false, true, false } : new[] { true, true, true, false, false },
            SideTrue = T("掌机端", "On the device"),
            SideFalse = tv ? T("电视端", "On the TV") : T("电脑端", "On the PC"),
        };
        _bodyTop = _rail.Height + 8;

        string prevText = T("上一步", "Back");
        _nextText = T("下一步", "Next");
        _lastText = doneText ?? T("已经是最后一步", "That's the last step");
        int prevW = Math.Max(88, TextRenderer.MeasureText(prevText, Theme.UiFont).Width + 32);
        int nextW = Math.Max(96, new[] { _nextText, _lastText }
            .Max(s => TextRenderer.MeasureText(s, Theme.UiFont).Width) + 36);
        _btnPrev = Theme.MakeButton(prevText, prevW);
        _btnNext = Theme.MakeButton(_nextText, nextW, true);

        _art = new GuideArt { Size = new Size(ArtW, ArtH) };
        _stepTitle = new Label
        {
            Font = _titleFont,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            AutoSize = false,
            UseMnemonic = false,
            Size = new Size(TextW, 30),
        };
        _stepBody = new Label
        {
            Font = Theme.UiFont,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            AutoSize = false,
            UseMnemonic = false,
            Size = new Size(TextW, 60),
        };
        _tipBox = new TipBox { Visible = false };

        // 正文区高度取所有步骤里最高的那一步（切换步骤时图、按钮都不跳动）
        int maxTextH = 0;
        foreach (var s in _steps)
        {
            int h = MeasureH(T(s.TitleZh, s.TitleEn), _titleFont, TextW) + 4 + 8;
            h += MeasureH(T(s.BodyZh, s.BodyEn), Theme.UiFont, TextW) + 4 + 12;
            string tip = T(s.TipZh, s.TipEn);
            if (tip.Length > 0) h += TipBox.CalcHeight(tip, TextW) + 12;
            maxTextH = Math.Max(maxTextH, h);
        }
        int bodyH = Math.Max(ArtH, maxTextH);
        int navY = _bodyTop + bodyH + 10;

        _art.Location = new Point(0, _bodyTop);
        _btnNext.Location = new Point(ContentW - nextW, navY);
        _btnPrev.Location = new Point(_btnNext.Left - 10 - prevW, navY);

        Controls.AddRange(new Control[] { _rail, _art, _stepTitle, _stepBody, _tipBox, _btnPrev, _btnNext });
        Size = new Size(ContentW, navY + _btnNext.Height);

        _btnPrev.Click += (_, _) => Prev();
        _btnNext.Click += (_, _) => Next();

        Go(0);
    }

    public void Prev()
    {
        if (_idx > 0) Go(_idx - 1);
    }

    public void Next()
    {
        if (_idx >= _steps.Length - 1)
        {
            if (_doneText != null) Completed?.Invoke();
            return;
        }
        Go(_idx + 1);
    }

    private void Go(int n)
    {
        _idx = Math.Clamp(n, 0, _steps.Length - 1);
        _rail.Index = _idx;
        _rail.Invalidate();
        ApplyStep(_idx);
        bool last = _idx == _steps.Length - 1;
        _btnPrev.Visible = _idx > 0;
        _btnNext.Text = last ? _lastText : _nextText;
        _btnNext.Enabled = !last || _doneText != null;
    }

    private void ApplyStep(int i)
    {
        var s = _steps[i];
        _art.Kind = s.Art;
        _stepTitle.Text = T(s.TitleZh, s.TitleEn);
        _stepTitle.Height = MeasureH(_stepTitle.Text, _titleFont, TextW) + 4;
        _stepBody.Text = T(s.BodyZh, s.BodyEn);
        _stepBody.Height = MeasureH(_stepBody.Text, Theme.UiFont, TextW) + 4;

        int yy = _bodyTop;
        _stepTitle.Location = new Point(TextX, yy);
        yy += _stepTitle.Height + 8;
        _stepBody.Location = new Point(TextX, yy);
        yy += _stepBody.Height + 12;

        string tip = T(s.TipZh, s.TipEn);
        _tipBox.Visible = tip.Length > 0;
        if (tip.Length > 0)
        {
            _tipBox.SetText(tip, TextW);
            _tipBox.Location = new Point(TextX, yy);
            yy += _tipBox.Height + 12;
        }
    }

    // ---------------- 子控件 ----------------

    /// <summary>步骤进度条：左边「掌机端 / 电脑端」标签 + 圆点 + 右边「第 n / N 步」。</summary>
    private sealed class StepRail : Control
    {
        private static readonly Font Small = new("Microsoft YaHei UI", 7.5f, FontStyle.Bold);
        private static readonly Font F8B = new("Microsoft YaHei UI", 8f, FontStyle.Bold);

        public int Index;
        public int Total = 5;
        public int DeviceCount = 3;
        public bool[]? Sides;          // 每一步归哪一边（true=掌机端，false=电脑端/电视端）
        public string SideTrue = "";
        public string SideFalse = "";

        public StepRail()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Height = 38;
            Font = Theme.UiFont;
            TabStop = false;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.ParentBack(this));

            bool devSide = Sides != null && Index >= 0 && Index < Sides.Length ? Sides[Index] : Index < DeviceCount;
            string side = devSide ? SideTrue : SideFalse;
            int pw = TextRenderer.MeasureText(side, Small).Width + 22;
            var pill = new Rectangle(0, (Height - 24) / 2, pw, 24);
            using (var p = Theme.RoundedPath(pill, 12))
            using (var b = new SolidBrush(devSide ? Color.FromArgb(34, 50, 74) : Color.FromArgb(44, 44, 58)))
                g.FillPath(b, p);
            TextRenderer.DrawText(g, side, Small, pill, devSide ? Theme.Accent : Color.FromArgb(190, 190, 220),
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            const int d = 10, gap = 9;
            int x = pill.Right + 16;
            int cy = Height / 2;
            for (int i = 0; i < Total; i++)
            {
                var r = new Rectangle(x, cy - d / 2, d, d);
                if (i < Index)
                {
                    using var b = new SolidBrush(Theme.Accent);
                    g.FillEllipse(b, r);
                }
                else if (i == Index)
                {
                    using var b = new SolidBrush(Color.White);
                    g.FillEllipse(b, r);
                    using var ring = new Pen(Theme.Accent, 2f);
                    g.DrawEllipse(ring, r.X - 2, r.Y - 2, r.Width + 4, r.Height + 4);
                }
                else
                {
                    using var pen = new Pen(Theme.ButtonBorder, 1.5f);
                    g.DrawEllipse(pen, r);
                }
                bool curSide = Sides != null && i < Sides.Length ? Sides[i] : i < DeviceCount;
                bool nextSide = i + 1 < Total
                    ? (Sides != null && i + 1 < Sides.Length ? Sides[i + 1] : i + 1 < DeviceCount)
                    : curSide;
                x += d + (i + 1 < Total && curSide != nextSide ? gap + 10 : gap);
            }

            string stepTxt = Lang.F("第 {0} / {1} 步", "Step {0} of {1}", Index + 1, Total);
            TextRenderer.DrawText(g, stepTxt, F8B, new Rectangle(Width - 200, 0, 200, Height), Theme.Text,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>小提示框：圆角深色底 + 左侧蓝条 + 自动换行的提示文字。</summary>
    private sealed class TipBox : Control
    {
        private const int PadX = 12, PadY = 9, BarW = 3;
        private string _text = "";

        public TipBox()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = Theme.UiFont;
            TabStop = false;
        }

        public static int CalcHeight(string text, int width)
        {
            int w = Math.Max(60, width - PadX * 2 - BarW - 6);
            return TextRenderer.MeasureText(text, Theme.UiFont, new Size(Math.Max(48, w), 0),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height + PadY * 2;
        }

        public void SetText(string text, int width)
        {
            _text = text;
            Width = width;
            Height = CalcHeight(text, width);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Theme.ParentBack(this));
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            using (var p = Theme.RoundedPath(r, 6))
            using (var bg = new SolidBrush(Theme.SectionBack))
                g.FillPath(bg, p);
            using (var b = new SolidBrush(Theme.Accent))
                g.FillRectangle(b, 8, r.Y + 8, BarW, Math.Max(2, r.Height - 16));
            TextRenderer.DrawText(g, _text, Theme.UiFont,
                new Rectangle(PadX + BarW + 4, PadY, Width - PadX * 2 - BarW - 6, Height - PadY * 2),
                Theme.Text, TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }
}
