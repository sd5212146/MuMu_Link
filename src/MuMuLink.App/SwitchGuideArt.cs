using System.Drawing.Drawing2D;

namespace MuMuLink.App;

internal enum GuideArtKind
{
    SdCard,
    RebootWait,
    HbMenu,
    TcpBridge,
    Wifi,
    PlayGame,
    PcMenu,
    PcSearch,
    PcFirewall,
    PcManualIp,
    Connected,
    // 安卓掌机（有线 / 无线）图文指导用
    UsbCable,
    DevOptions,
    AllowUsbDebug,
    WirelessDebug,
    PcConnectGeneric,
    AndroidConnected,
    TvPick,
}

/// <summary>
/// 图文教程里的示意图：全部代码自绘（不依赖外部图片），文字按当前语言中英双语。
/// 画布约 430×262；字体都控制在 9pt 以内，高 DPI 下文字也放得下。
/// 坐标是按 96dpi 像素画的，和项目里其它自绘控件（WizardCard/DeviceList）一个风格。
/// </summary>
internal sealed class GuideArt : Control
{
    private static readonly Font F7 = new("Microsoft YaHei UI", 7f);
    private static readonly Font F7B = new("Microsoft YaHei UI", 7f, FontStyle.Bold);
    private static readonly Font F8 = new("Microsoft YaHei UI", 8f);
    private static readonly Font F8B = new("Microsoft YaHei UI", 8f, FontStyle.Bold);
    private static readonly Font F9B = new("Microsoft YaHei UI", 9f, FontStyle.Bold);

    private static readonly Color Canvas = Color.FromArgb(30, 34, 41);
    private static readonly Color Card = Color.FromArgb(40, 44, 51);
    private static readonly Color CardHi = Color.FromArgb(50, 56, 66);
    private static readonly Color SwitchRed = Color.FromArgb(255, 69, 84);
    private static readonly Color SwitchBlue = Color.FromArgb(0, 195, 227);
    private static readonly Color PillRed = Color.FromArgb(92, 42, 44);
    private static readonly Color PillRedText = Color.FromArgb(255, 150, 150);

    private const TextFormatFlags FlagsLeft = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                              TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis;
    private const TextFormatFlags FlagsWrap = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding;
    private const TextFormatFlags FlagsWrapLeftTop = TextFormatFlags.Left | TextFormatFlags.Top | FlagsWrap;

    private GuideArtKind _kind;

    public GuideArtKind Kind
    {
        get => _kind;
        set { if (_kind == value) return; _kind = value; Invalidate(); }
    }

    public GuideArt()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                 ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Font = Theme.UiFont;
        TabStop = false;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Theme.ParentBack(this));
        var r = new Rectangle(0, 0, Width - 1, Height - 1);
        FillRound(g, r, 10, Canvas, Theme.Line);
        var state = g.Save();
        using (var clip = RRect(new Rectangle(r.X + 2, r.Y + 2, r.Width - 4, r.Height - 4), 9))
            g.SetClip(clip, CombineMode.Intersect);
        switch (_kind)
        {
            case GuideArtKind.SdCard: DrawSdCard(g, Width, Height); break;
            case GuideArtKind.RebootWait: DrawRebootWait(g, Width, Height); break;
            case GuideArtKind.HbMenu: DrawHbMenu(g, Width, Height); break;
            case GuideArtKind.TcpBridge: DrawTcpBridge(g, Width, Height); break;
            case GuideArtKind.Wifi: DrawWifi(g, Width, Height); break;
            case GuideArtKind.PlayGame: DrawPlayGame(g, Width, Height); break;
            case GuideArtKind.PcMenu: DrawPcMenu(g, Width, Height); break;
            case GuideArtKind.PcSearch: DrawPcSearch(g, Width, Height); break;
            case GuideArtKind.PcFirewall: DrawPcFirewall(g, Width, Height); break;
            case GuideArtKind.PcManualIp: DrawPcManualIp(g, Width, Height); break;
            case GuideArtKind.Connected: DrawConnected(g, Width, Height); break;
            case GuideArtKind.UsbCable: DrawUsbCable(g, Width, Height); break;
            case GuideArtKind.DevOptions: DrawDevOptions(g, Width, Height); break;
            case GuideArtKind.AllowUsbDebug: DrawAllowUsbDebug(g, Width, Height); break;
            case GuideArtKind.WirelessDebug: DrawWirelessDebug(g, Width, Height); break;
            case GuideArtKind.PcConnectGeneric: DrawPcConnectGeneric(g, Width, Height); break;
            case GuideArtKind.AndroidConnected: DrawAndroidConnected(g, Width, Height); break;
            case GuideArtKind.TvPick: DrawTvPick(g, Width, Height); break;
        }
        g.Restore(state);
    }

    // ---------------- 11 张图 ----------------

    /// <summary>① 把 SysDVR.zip 解压到内存卡根目录。</summary>
    private static void DrawSdCard(Graphics g, int w, int h)
    {
        var zip = new Rectangle(22, 24, 166, 58);
        FillRound(g, zip, 8, Card, Theme.Line);
        var ico = new Rectangle(zip.X + 12, zip.Y + 11, 30, 36);
        FillRound(g, ico, 4, CardHi, Theme.ButtonBorder);
        for (int i = 0; i < 3; i++)
            Line(g, Theme.TextDim, 1.5f, new Point(ico.X + 9, ico.Y + 10 + i * 7), new Point(ico.X + 21, ico.Y + 10 + i * 7));
        Txt(g, "SysDVR.zip", F8B, new Rectangle(zip.X + 50, zip.Y + 10, zip.Width - 58, 20), Theme.Text, FlagsLeft);
        Txt(g, Lang.T("要解压的文件", "the file to extract"), F7, new Rectangle(zip.X + 50, zip.Y + 32, zip.Width - 58, 18), Theme.TextDim, FlagsLeft);

        ArrowDown(g, new Point(zip.X + 58, zip.Bottom + 2), new Point(zip.X + 58, zip.Bottom + 16));

        var tree = new Rectangle(22, 100, 214, h - 100 - 18);
        FillRound(g, tree, 8, Card, Theme.Line);
        Txt(g, Lang.T("内存卡根目录", "SD card root"), F8B, new Rectangle(tree.X + 12, tree.Y + 8, tree.Width - 24, 20), Theme.Text, FlagsLeft);
        Txt(g, "├ atmosphere/contents/", F7, new Rectangle(tree.X + 12, tree.Y + 32, tree.Width - 24, 18), Theme.Accent, FlagsLeft);
        Txt(g, "└ switch/", F7, new Rectangle(tree.X + 12, tree.Y + 50, tree.Width - 24, 18), Theme.Accent, FlagsLeft);
        Txt(g, Lang.T("「SysDVR 设置」在这里面，到 hbmenu 里打开", "SysDVR Settings is here; open it from hbmenu"), F7,
            new Rectangle(tree.X + 12, tree.Y + 72, tree.Width - 24, 40), Theme.Value, FlagsWrapLeftTop);
        Txt(g, Lang.T("（直接解压到根目录）", "(extract straight to the root)"), F7,
            new Rectangle(tree.X + 12, tree.Y + 116, tree.Width - 24, 18), Theme.TextDim, FlagsLeft);

        var sd = new Rectangle(w - 150, 34, 122, 190);
        FillRound(g, sd, 14, CardHi, Theme.ButtonBorder);
        using (var cut = new SolidBrush(Canvas))
            g.FillPolygon(cut, new[] { new Point(sd.Right - 36, sd.Y - 2), new Point(sd.Right + 2, sd.Y - 2), new Point(sd.Right + 2, sd.Y + 36) });
        var lab = new Rectangle(sd.X + 14, sd.Y + 62, sd.Width - 28, 72);
        FillRound(g, lab, 6, Canvas);
        TxtMid(g, Lang.T("SD 卡", "SD card"), F9B, new Rectangle(lab.X, lab.Y + 10, lab.Width, 26), Theme.Text);
        TxtMid(g, Lang.T("根目录", "root"), F7, new Rectangle(lab.X, lab.Y + 40, lab.Width, 18), Theme.TextDim);
    }

    /// <summary>② 重启后等 20~30 秒。</summary>
    private static void DrawRebootWait(Graphics g, int w, int h)
    {
        (string Title, string Sub)[] rows =
        {
            (Lang.T("重启 Switch", "Reboot the Switch"),
             Lang.T("长按电源键 → 电源选项 → 重新启动", "Hold Power → Power Options → Restart")),
            (Lang.T("开机后等 20~30 秒", "Wait 20-30 s after boot"),
             Lang.T("后台服务启动要时间，别急着点开设置", "The background service needs time to start")),
            (Lang.T("再打开「SysDVR 设置」", "Then open SysDVR Settings"),
             Lang.T("看到 TCP 桥接这一页就对了", "You should see the TCP Bridge page")),
        };
        int rowH = (h - 40) / rows.Length;
        for (int i = 0; i < rows.Length; i++)
        {
            int y = 20 + i * rowH;
            Badge(g, 22, y + 2, 26, (i + 1).ToString());
            Txt(g, rows[i].Title, F8B, new Rectangle(60, y, w - 84, 22), Theme.Text, FlagsLeft);
            Txt(g, rows[i].Sub, F7, new Rectangle(60, y + 24, w - 84, rowH - 26), Theme.TextDim, FlagsWrapLeftTop);
        }
    }

    /// <summary>③ 进入 hbmenu：Switch 桌面按住 R 键再点「相册」，进 hbmenu 打开「SysDVR 设置」。</summary>
    private static void DrawHbMenu(Graphics g, int w, int h)
    {
        // 左：Switch 桌面 —— 按住 R 键，再点底部「相册」
        var home = new Rectangle(18, 22, 164, h - 44);
        FillRound(g, home, 10, Card, Theme.Line);
        Txt(g, Lang.T("Switch 桌面", "Switch home"), F8B, new Rectangle(home.X + 12, home.Y + 10, home.Width - 24, 20), Theme.Text, FlagsLeft);
        for (int i = 0; i < 4; i++)
        {
            var tile = new Rectangle(home.X + 14 + i * 34, home.Y + 40, 28, 28);
            FillRound(g, tile, 6, i % 2 == 0 ? Color.FromArgb(52, 78, 110) : CardHi, Theme.ButtonBorder);
            using var ic = new SolidBrush(Color.FromArgb(120, Theme.Accent));
            g.FillEllipse(ic, tile.X + 9, tile.Y + 9, 10, 10);
        }
        Badge(g, home.X + 12, home.Y + 80, 22, "1");
        Txt(g, Lang.T("按住 R 键不松手", "Hold the R button"), F8, new Rectangle(home.X + 40, home.Y + 80, home.Width - 46, 22), Theme.Text, FlagsLeft);
        Txt(g, Lang.T("（右上角的肩键）", "(top-right shoulder)"), F7,
            new Rectangle(home.X + 12, home.Y + 104, home.Width - 24, 18), Theme.TextDim, FlagsLeft);
        ArrowDown(g, new Point(home.X + 23, home.Y + 128), new Point(home.X + 23, home.Y + 154));
        Badge(g, home.X + 12, home.Y + 158, 22, "2");
        var album = new Rectangle(home.X + 42, home.Y + 154, home.Width - 54, 42);
        FillRound(g, album, 7, Color.FromArgb(40, Theme.Accent), Theme.Accent, 1.4f);
        FillRound(g, new Rectangle(album.X + 7, album.Y + 7, 28, 28), 5, Theme.AccentStrong);
        using (var m = new SolidBrush(Color.White))
        {
            g.FillPolygon(m, new[] { new Point(album.X + 11, album.Y + 29), new Point(album.X + 19, album.Y + 19), new Point(album.X + 27, album.Y + 29) });
            g.FillEllipse(m, album.X + 25, album.Y + 12, 5, 5);
        }
        TxtMid(g, Lang.T("点「相册」", "Tap Album"), F8B, new Rectangle(album.X + 36, album.Y, album.Width - 40, album.Height), Color.White);
        var key = new Rectangle(album.Right - 32, album.Y - 9, 24, 19);
        FillRound(g, key, 5, SwitchRed, Color.FromArgb(255, 150, 150));
        TxtMid(g, "R", F8B, key, Color.White);

        // 右：hbmenu 网格 —— 找到「SysDVR 设置」点开
        var brew = new Rectangle(202, 22, w - 202 - 18, h - 44);
        FillRound(g, brew, 10, Color.FromArgb(32, 37, 45), Theme.Line);
        Txt(g, "hbmenu", F8B, new Rectangle(brew.X + 12, brew.Y + 10, 84, 20), Theme.Accent, FlagsLeft);
        Txt(g, Lang.T("自制程序菜单", "homebrew menu"), F7, new Rectangle(brew.X + 82, brew.Y + 12, brew.Width - 88, 18), Theme.TextDim, FlagsLeft);
        using (var pen = new Pen(Theme.Value, 1.8f))
            g.DrawLine(pen, home.Right + 2, home.Bottom - 40, brew.X - 6, home.Bottom - 40);
        using (var ar = new SolidBrush(Theme.Value))
            g.FillPolygon(ar, new[] { new Point(brew.X - 1, home.Bottom - 40), new Point(brew.X - 8, home.Bottom - 45), new Point(brew.X - 8, home.Bottom - 35) });

        (string Label, Color Bg, bool Hot)[] apps =
        {
            (Lang.T("其他程序", "Other apps"), CardHi, false),
            (Lang.T("相册", "Album"), Color.FromArgb(44, 70, 104), false),
            (Lang.T("SysDVR 设置", "SysDVR Settings"), Color.FromArgb(46, 124, 224), true),
            (Lang.T("游戏", "Games"), Color.FromArgb(52, 96, 74), false),
        };
        const int tw = 48, gap = 16, rowGap = 72;
        int gx = brew.X + (brew.Width - (tw * 2 + gap)) / 2;
        int gy = brew.Y + 36;
        for (int i = 0; i < apps.Length; i++)
        {
            int cx = gx + (i % 2) * (tw + gap);
            int cy = gy + (i / 2) * rowGap;
            var tile = new Rectangle(cx, cy, tw, tw);
            if (apps[i].Hot) FillRound(g, Rectangle.Inflate(tile, 2, 2), 11, Color.FromArgb(40, Theme.Accent), Theme.Accent, 1.6f);
            FillRound(g, tile, 9, apps[i].Bg, apps[i].Hot ? Theme.Accent : Theme.ButtonBorder);
            if (apps[i].Hot) TxtMid(g, "S", F9B, tile, Color.White);
            else
            {
                using var dot = new SolidBrush(Color.FromArgb(150, Color.White));
                g.FillEllipse(dot, tile.X + tw / 2 - 8, tile.Y + tw / 2 - 8, 16, 16);
            }
            TxtMid(g, apps[i].Label, apps[i].Hot ? F7B : F7, new Rectangle(cx - 22, tile.Bottom + 4, tw + 44, 18),
                apps[i].Hot ? Color.White : Theme.TextDim);
        }
        var tip = new Rectangle(brew.X + 10, brew.Bottom - 30, brew.Width - 20, 24);
        FillRound(g, tip, 12, Color.FromArgb(34, 58, 48));
        TxtMid(g, Lang.T("③ 找到「SysDVR 设置」点开", "3) Open \"SysDVR Settings\""), F7B, tip, Theme.Value);
    }

    /// <summary>④ SysDVR 设置：切 TCP 桥接 → 设为默认 → 保存并退出。</summary>
    private static void DrawTcpBridge(Graphics g, int w, int h)
    {
        var scr = new Rectangle(22, 22, w - 44, h - 44);
        FillRound(g, scr, 12, Color.FromArgb(36, 40, 47), Theme.Line);

        FillRound(g, new Rectangle(scr.X + 14, scr.Y + 11, 20, 20), 4, Theme.AccentStrong);
        TxtMid(g, "S", F7B, new Rectangle(scr.X + 14, scr.Y + 11, 20, 20), Color.White);
        Txt(g, Lang.T("SysDVR 设置", "SysDVR Settings"), F8B, new Rectangle(scr.X + 42, scr.Y + 10, scr.Width - 60, 22), Theme.Text, FlagsLeft);
        Line(g, Theme.Line, 1f, new Point(scr.X + 12, scr.Y + 40), new Point(scr.Right - 12, scr.Y + 40));

        int rx = scr.X + 14, rw = scr.Width - 28, rh = 32, gap = 7;
        int y = scr.Y + 50;

        // 别的模式（红的「已启动」= 现在不是 TCP 桥接）
        var r1 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r1, 6, Theme.FieldBack, Theme.Line);
        using (var pen = new Pen(Theme.ButtonBorder, 1.5f))
            g.DrawEllipse(pen, r1.X + 8, r1.Y + rh / 2 - 4, 8, 8);
        Txt(g, Lang.T("简单网络模式（RTSP）", "Simple network (RTSP)"), F8,
            new Rectangle(r1.X + 28, r1.Y, r1.Width - 28 - 74, rh), Theme.TextDim, FlagsLeft);
        Pill(g, new Rectangle(r1.Right - 8 - 64, r1.Y + 5, 64, rh - 10), Lang.T("已启动", "Active"), PillRed, PillRedText);
        y += rh + gap;

        // ① TCP 桥接
        var r2 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r2, 6, Color.FromArgb(40, Theme.AccentStrong), Theme.Accent);
        Badge(g, r2.X + 8, r2.Y + 5, 22, "1");
        Txt(g, Lang.T("TCP 桥接", "TCP Bridge"), F8B, new Rectangle(r2.X + 36, r2.Y, r2.Width - 36 - 74, rh), Color.White, FlagsLeft);
        Pill(g, new Rectangle(r2.Right - 8 - 64, r2.Y + 5, 64, rh - 10), Lang.T("开启", "On"), Theme.Value, Color.FromArgb(16, 36, 27));
        y += rh + gap;

        // ② 启动时将当前模式设置为默认值
        var r3 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r3, 6, Theme.FieldBack, Theme.Line);
        Badge(g, r3.X + 8, r3.Y + 5, 22, "2");
        Txt(g, Lang.T("启动时将当前模式设置为默认值", "Set current mode as default"), F7B,
            new Rectangle(r3.X + 36, r3.Y, r3.Width - 36 - 40, rh), Theme.Text, FlagsLeft);
        CheckMark(g, r3.Right - 26, r3.Y + (rh - 16) / 2, 16);
        y += rh + gap;

        // ③ 保存并退出
        var r4 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r4, 6, Theme.ControlBack, Theme.ButtonBorder);
        Badge(g, r4.X + 8, r4.Y + 5, 22, "3");
        TxtMid(g, Lang.T("保存并退出", "Save and exit"), F8B, new Rectangle(r4.X + 34, r4.Y, r4.Width - 42, rh), Theme.Text);
    }

    /// <summary>④ Switch 和电脑连同一个 Wi-Fi。</summary>
    private static void DrawWifi(Graphics g, int w, int h)
    {
        var rt = new Rectangle(w / 2 - 74, 42, 148, 46);
        Line(g, Theme.ButtonBorder, 2f, new Point(rt.X + 26, rt.Y), new Point(rt.X + 16, 16));
        Line(g, Theme.ButtonBorder, 2f, new Point(rt.Right - 26, rt.Y), new Point(rt.Right - 16, 16));
        FillRound(g, rt, 8, CardHi, Theme.ButtonBorder);
        using (var dot = new SolidBrush(Theme.Value)) g.FillEllipse(dot, rt.X + 14, rt.Y + 8, 6, 6);
        using (var dot = new SolidBrush(Theme.Line))
        {
            g.FillEllipse(dot, rt.X + 26, rt.Y + 8, 6, 6);
            g.FillEllipse(dot, rt.X + 38, rt.Y + 8, 6, 6);
        }
        TxtMid(g, Lang.T("同一个路由器", "Same router"), F8B, new Rectangle(rt.X, rt.Y + 16, rt.Width, 24), Theme.Text);

        var sw = new Rectangle(28, 150, 160, 72);
        var pc = new Rectangle(w - 188, 142, 160, 82);
        int cx = w / 2;
        var swTop = new Point(sw.Right - 22, sw.Y - 4);
        var pcTop = new Point(pc.Right - 22, pc.Y - 4);
        using (var pen = new Pen(Theme.Accent, 1.8f))
        {
            g.DrawLine(pen, cx, rt.Bottom, swTop.X, swTop.Y);
            g.DrawLine(pen, cx, rt.Bottom, pcTop.X, pcTop.Y);
        }
        using (var db = new SolidBrush(Theme.Value))
        {
            g.FillEllipse(db, cx - 4, rt.Bottom - 4, 8, 8);
            g.FillEllipse(db, swTop.X - 4, swTop.Y - 4, 8, 8);
            g.FillEllipse(db, pcTop.X - 4, pcTop.Y - 4, 8, 8);
        }

        TxtMid(g, "Nintendo Switch", F7B, new Rectangle(sw.X, sw.Y - 24, sw.Width, 20), Theme.Text);
        DrawSwitchMini(g, sw, true);

        TxtMid(g, Lang.T("这台电脑", "This PC"), F7B, new Rectangle(pc.X, pc.Y - 24, pc.Width, 20), Theme.Text);
        DrawMonitor(g, pc);

        string warn = Lang.T("别开：VPN / 访客网络 / AP 隔离", "Avoid: VPN / guest network / AP isolation");
        int tw = TextRenderer.MeasureText(warn, F7B).Width;
        var wp = new Rectangle((w - tw - 36) / 2, h - 38, tw + 36, 24);
        FillRound(g, wp, 12, Color.FromArgb(52, 45, 34), Color.FromArgb(110, 88, 52));
        TxtMid(g, warn, F7B, wp, Theme.Warn);
    }

    /// <summary>⑤ 打开一个游戏才有画面。</summary>
    private static void DrawPlayGame(Graphics g, int w, int h)
    {
        TxtMid(g, "Nintendo Switch", F7B, new Rectangle(22, 34, 204, 20), Theme.Text);
        DrawSwitchMini(g, new Rectangle(24, 58, 200, 108), true);
        TxtMid(g, Lang.T("打开一个游戏", "Launch a game"), F8B, new Rectangle(22, 180, 204, 22), Theme.Value);
        TxtMid(g, Lang.T("（桌面不投是正常的）", "(home menu is never captured)"), F7, new Rectangle(22, 206, 204, 18), Theme.TextDim);

        (string Text, Color C)[] items =
        {
            (Lang.T("游戏画面 + 声音 → 电脑", "Game video + audio → PC"), Theme.Value),
            (Lang.T("桌面 / 相册 / 菜单 → 不投", "Home menu / album → not captured"), Theme.Warn),
            (Lang.T("回桌面会提示，回游戏自动恢复", "Back in game: resumes automatically"), Theme.TextDim),
        };
        int iy = 62;
        foreach (var (text, c) in items)
        {
            using (var b = new SolidBrush(c)) g.FillEllipse(b, 250, iy + 5, 10, 10);
            Txt(g, text, F8, new Rectangle(270, iy, w - 270 - 16, 48), Theme.Text, FlagsWrapLeftTop);
            iy += 62;
        }
    }

    /// <summary>⑥ MuMuLink 菜单：连接 → 连接 Switch。</summary>
    private static void DrawPcMenu(Graphics g, int w, int h)
    {
        var bar = new Rectangle(20, 22, w - 40, 34);
        FillRound(g, bar, 6, Theme.BarBack, Theme.Line);
        string[] items =
        {
            Lang.T("连接", "Connect"), Lang.T("画面", "Picture"),
            Lang.T("声音", "Sound"), Lang.T("关于", "About"),
        };
        int x = bar.X + 12;
        for (int i = 0; i < items.Length; i++)
        {
            int tw = TextRenderer.MeasureText(items[i], F8).Width;
            var ir = new Rectangle(x, bar.Y + 4, tw + 16, bar.Height - 8);
            if (i == 0) FillRound(g, ir, 4, Theme.AccentStrong);
            TxtMid(g, items[i], i == 0 ? F8B : F8, ir, i == 0 ? Color.White : Theme.Text);
            x = ir.Right + 4;
        }

        string[] sub =
        {
            Lang.T("有线连接", "Connect via USB"),
            Lang.T("连接 Switch", "Connect Switch"),
            Lang.T("连接安卓 TV", "Connect Android TV"),
            Lang.T("断开连接", "Disconnect"),
            Lang.T("快捷检查", "Quick check"),
        };
        const int itemH = 26;
        var dd = new Rectangle(bar.X + 4, bar.Bottom + 2, 210, sub.Length * itemH + 8);
        FillRound(g, dd, 6, Theme.BarBack, Theme.ButtonBorder);
        for (int i = 0; i < sub.Length; i++)
        {
            var ir = new Rectangle(dd.X + 4, dd.Y + 4 + i * itemH, dd.Width - 8, itemH - 2);
            bool hot = i == 1;
            if (hot) FillRound(g, ir, 4, Theme.AccentStrong);
            Txt(g, sub[i], hot ? F8B : F8, new Rectangle(ir.X + 10, ir.Y, ir.Width - 14, ir.Height),
                hot ? Color.White : Theme.Text, FlagsLeft);
        }
        DrawCursor(g, dd.X + 152, dd.Y + 8 + 1 * itemH, 1.15f);
    }

    /// <summary>⑦ 自动搜到 Switch，点它再点「连接」。</summary>
    private static void DrawPcSearch(Graphics g, int w, int h)
    {
        var win = new Rectangle(20, 20, w - 40, h - 40);
        FillRound(g, win, 10, Theme.WindowBack, Theme.ButtonBorder);
        Txt(g, Lang.T("连接 Switch", "Connect Switch"), F9B, new Rectangle(win.X + 16, win.Y + 10, win.Width - 32, 24), Theme.Text, FlagsLeft);
        Txt(g, Lang.T("在列表里点一下它，再点右下角「连接」", "Select it in the list, then click Connect at bottom right"), F7,
            new Rectangle(win.X + 16, win.Y + 36, win.Width - 32, 18), Theme.TextDim, FlagsLeft);

        var list = new Rectangle(win.X + 16, win.Y + 60, win.Width - 32, 58);
        FillRound(g, list, 6, Theme.FieldBack, Theme.Line);
        var row = new Rectangle(list.X + 4, list.Y + 4, list.Width - 8, list.Height - 8);
        FillRound(g, row, 5, Color.FromArgb(40, Theme.Accent), Color.FromArgb(160, Theme.Accent));
        using (var db = new SolidBrush(Theme.Value)) g.FillEllipse(db, row.X + 12, row.Y + row.Height / 2 - 4, 8, 8);
        Txt(g, "Nintendo Switch", F8B, new Rectangle(row.X + 28, row.Y, row.Width - 34, row.Height), Color.White, FlagsLeft);

        Txt(g, "Switch IP", F7, new Rectangle(win.X + 16, win.Y + 128, 80, 18), Theme.TextDim, FlagsLeft);
        var field = new Rectangle(win.X + 16, win.Y + 148, 148, 30);
        FillRound(g, field, 5, Theme.FieldBack, Theme.Line);
        Txt(g, "192.168.1.50", F7, new Rectangle(field.X + 8, field.Y, field.Width - 16, field.Height), Theme.TextDim, FlagsLeft);

        int by = win.Bottom - 14 - 30;
        var rb = new Rectangle(win.Right - 16 - 92 - 10 - 96, by, 96, 30);
        FillRound(g, rb, 6, Theme.ControlBack, Theme.ButtonBorder);
        TxtMid(g, Lang.T("重新搜索", "Search again"), F7, rb, Theme.Text);
        var btn = new Rectangle(win.Right - 16 - 92, by, 92, 30);
        FillRound(g, btn, 6, Theme.AccentStrong, Theme.Accent);
        TxtMid(g, Lang.T("连接", "Connect"), F8B, btn, Color.White);
        DrawCursor(g, btn.Right - 34, btn.Bottom - 14, 1.15f);
    }

    /// <summary>⑧ Windows 防火墙弹窗：点「允许访问」。</summary>
    private static void DrawPcFirewall(Graphics g, int w, int h)
    {
        var win = new Rectangle(24, 24, w - 48, h - 48);
        FillRound(g, win, 10, Color.FromArgb(37, 41, 49), Theme.ButtonBorder);
        Txt(g, Lang.T("Windows 安全中心警报", "Windows Security Alert"), F8B, new Rectangle(win.X + 16, win.Y + 12, win.Width - 32, 20), Theme.Text, FlagsLeft);
        Line(g, Theme.Line, 1f, new Point(win.X + 12, win.Y + 38), new Point(win.Right - 12, win.Y + 38));

        using (var sh = ShieldPath(new Rectangle(win.X + 22, win.Y + 58, 40, 46)))
        using (var b = new SolidBrush(Theme.AccentStrong))
            g.FillPath(b, sh);

        int tx = win.X + 76, tw = win.Width - 76 - 16;
        Txt(g, Lang.T("Windows 防火墙已阻止 MuMuLink 的某些功能", "Windows Firewall has blocked some features of MuMuLink"),
            F8B, new Rectangle(tx, win.Y + 50, tw, 42), Theme.Text, FlagsWrapLeftTop);
        Txt(g, "MuMuLink.exe", F8B, new Rectangle(tx, win.Y + 96, tw, 18), Theme.Accent, FlagsLeft);
        Txt(g, Lang.T("网络：专用 + 公用（UDP 19999）", "Networks: private + public (UDP 19999)"), F7,
            new Rectangle(tx, win.Y + 116, tw, 18), Theme.TextDim, FlagsLeft);
        Txt(g, Lang.T("在弹窗里点「允许访问」", "Click \"Allow access\" in the prompt"), F7B,
            new Rectangle(tx, win.Y + 136, tw, 18), Theme.Warn, FlagsLeft);

        int by = win.Bottom - 14 - 30;
        var cancel = new Rectangle(win.Right - 14 - 96 - 8 - 72, by, 72, 30);
        FillRound(g, cancel, 6, Theme.ControlBack, Theme.ButtonBorder);
        TxtMid(g, Lang.T("取消", "Cancel"), F8B, cancel, Theme.Text);
        var allow = new Rectangle(win.Right - 14 - 96, by, 96, 30);
        FillRound(g, allow, 6, Theme.AccentStrong, Theme.Accent);
        TxtMid(g, Lang.T("允许访问", "Allow access"), F8B, allow, Color.White);
        DrawCursor(g, allow.Right - 38, allow.Bottom - 14, 1.15f);
    }

    /// <summary>⑨ 在 Switch 上看 IP，填进 Switch IP 框。</summary>
    private static void DrawPcManualIp(Graphics g, int w, int h)
    {
        var sw = new Rectangle(20, 24, 186, h - 48);
        FillRound(g, sw, 10, Card, Theme.Line);
        Txt(g, Lang.T("Switch 上查 IP", "Find IP on Switch"), F8B, new Rectangle(sw.X + 12, sw.Y + 8, sw.Width - 24, 20), Theme.Text, FlagsLeft);
        Txt(g, Lang.T("设置 → 互联网 → 互联网设置", "System Settings → Internet → Internet Settings"), F7,
            new Rectangle(sw.X + 12, sw.Y + 28, sw.Width - 24, 46), Theme.Accent, FlagsWrapLeftTop);

        var ipRow = new Rectangle(sw.X + 10, sw.Y + 78, sw.Width - 20, 52);
        FillRound(g, ipRow, 6, Theme.FieldBack, Theme.Accent);
        Txt(g, Lang.T("IP 地址", "IP address"), F7, new Rectangle(ipRow.X + 10, ipRow.Y + 5, ipRow.Width - 20, 16), Theme.TextDim, FlagsLeft);
        Txt(g, "192.168.1.50", F8B, new Rectangle(ipRow.X + 10, ipRow.Y + 25, ipRow.Width - 20, 20), Color.White, FlagsLeft);

        var maskRow = new Rectangle(sw.X + 10, sw.Y + 134, sw.Width - 20, 30);
        FillRound(g, maskRow, 6, Theme.FieldBack, Theme.Line);
        Txt(g, Lang.T("子网掩码", "Subnet mask"), F7, new Rectangle(maskRow.X + 10, maskRow.Y, 78, maskRow.Height), Theme.TextDim, FlagsLeft);
        Txt(g, "255.255.255.0", F7, new Rectangle(maskRow.X + 88, maskRow.Y, maskRow.Width - 96, maskRow.Height), Theme.TextDim, FlagsLeft);
        Txt(g, Lang.T("（SysDVR 设置里 rtsp://IP:6666/ 也能看到）", "(also shown in SysDVR Settings: rtsp://IP:6666/)"), F7,
            new Rectangle(sw.X + 12, sw.Y + 168, sw.Width - 24, 44), Theme.TextDim, FlagsWrapLeftTop);

        int rx = 232, rw = w - rx - 20;
        Txt(g, Lang.T("填到 MuMuLink 的 Switch IP 框", "Type it into the Switch IP box"), F8B,
            new Rectangle(rx, 42, rw, 42), Theme.Text, FlagsWrapLeftTop);
        var field = new Rectangle(rx, 92, rw, 36);
        FillRound(g, field, 6, Theme.FieldBack, Theme.Accent, 1.6f);
        Txt(g, "192.168.1.50", F8B, new Rectangle(field.X + 10, field.Y, field.Width - 20, field.Height), Theme.Text, FlagsLeft);
        var btn = new Rectangle(rx, 142, 104, 32);
        FillRound(g, btn, 6, Theme.AccentStrong, Theme.Accent);
        TxtMid(g, Lang.T("连接", "Connect"), F8B, btn, Color.White);
        DrawCursor(g, btn.Right - 34, btn.Bottom - 14, 1.15f);
        Txt(g, Lang.T("连上后画面和声音就都来了", "Video and sound start once connected"), F7,
            new Rectangle(rx, 190, rw, 34), Theme.TextDim, FlagsWrapLeftTop);

        Line(g, Theme.Accent, 1.8f, new Point(208, 108), new Point(rx - 6, 110));
        using var arrow = new SolidBrush(Theme.Accent);
        g.FillPolygon(arrow, new[] { new Point(rx - 2, 110), new Point(rx - 10, 105), new Point(rx - 10, 115) });
    }

    /// <summary>⑩ 连上之后：回桌面画面区会这样提示，回游戏自动恢复。</summary>
    private static void DrawConnected(Graphics g, int w, int h)
    {
        var win = new Rectangle(18, 18, w - 36, h - 36);
        FillRound(g, win, 10, Theme.WindowBack, Theme.ButtonBorder);

        Txt(g, "MuMu Link", F7B, new Rectangle(win.X + 12, win.Y + 4, 140, 18), Theme.Accent, FlagsLeft);
        int brandW = TextRenderer.MeasureText("MuMu Link", F7B).Width;
        Txt(g, Lang.T("连接   画面   声音   关于", "Connect   Picture   Sound   About"), F7,
            new Rectangle(win.X + 20 + brandW, win.Y + 4, win.Width - brandW - 34, 18), Theme.TextDim, FlagsLeft);
        Line(g, Theme.Line, 1f, new Point(win.X, win.Y + 26), new Point(win.Right, win.Y + 26));

        var pic = new Rectangle(win.X + 1, win.Y + 27, win.Width - 2, win.Height - 27 - 20);
        using (var lg = new LinearGradientBrush(pic, Color.FromArgb(40, 90, 126), Color.FromArgb(18, 34, 52), LinearGradientMode.Vertical))
            g.FillRectangle(lg, pic);
        // 假游戏画面：地面 + 两块砖 + 一个红球
        using (var gr = new SolidBrush(Color.FromArgb(58, 126, 92)))
            g.FillRectangle(gr, pic.X, pic.Y + pic.Height - 26, pic.Width, 26);
        using (var yl = new SolidBrush(Color.FromArgb(220, 178, 72)))
        {
            g.FillRectangle(yl, pic.X + 34, pic.Y + pic.Height - 46, 18, 18);
            g.FillRectangle(yl, pic.X + 52, pic.Y + pic.Height - 46, 18, 18);
        }
        using (var rd = new SolidBrush(Color.FromArgb(226, 92, 86)))
            g.FillEllipse(rd, pic.X + pic.Width - 80, pic.Y + 36, 26, 26);

        // 中间提示卡（和 MuMuLink 实际提示同样式）
        int cw = Math.Min(pic.Width - 40, 320), ch = 102;
        var card = new Rectangle(pic.X + (pic.Width - cw) / 2, pic.Y + (pic.Height - ch) / 2, cw, ch);
        FillRound(g, card, 10, Color.FromArgb(238, 26, 30, 38), Color.FromArgb(120, 96, 106, 122));
        TxtMid(g, Lang.T("Switch 现在没有画面", "Switch is not streaming video"), F9B,
            new Rectangle(card.X + 8, card.Y + 10, card.Width - 16, 24), Color.White);
        TxtMid(g, Lang.T("SysDVR 只投游戏画面：回到桌面、", "SysDVR only captures games — on the home menu,"), F7,
            new Rectangle(card.X + 6, card.Y + 40, card.Width - 12, 16), Theme.TextDim);
        TxtMid(g, Lang.T("游戏暂停或退出时画面会停在这里。", "or when the game is paused, the picture stops."), F7,
            new Rectangle(card.X + 6, card.Y + 58, card.Width - 12, 16), Theme.TextDim);
        TxtMid(g, Lang.T("回到游戏自动恢复，不用重连。", "Back in a game it resumes — no reconnect."), F7,
            new Rectangle(card.X + 6, card.Y + 80, card.Width - 12, 16), Theme.Value);

        Txt(g, "FPS 30 · " + Lang.T("已连接 Nintendo Switch（SysDVR）", "Connected to Nintendo Switch (SysDVR)"), F7,
            new Rectangle(win.X + 10, win.Bottom - 20, win.Width - 20, 18), Theme.TextDim, FlagsLeft);
    }

    /// <summary>安卓①：用数据线把掌机连到电脑。</summary>
    private static void DrawUsbCable(Graphics g, int w, int h)
    {
        var phone = new Rectangle(28, 46, 92, 150);
        TxtMid(g, Lang.T("掌机", "Device"), F7B, new Rectangle(phone.X - 10, 22, phone.Width + 20, 20), Theme.Text);
        DrawPhone(g, phone, true);

        var pc = new Rectangle(w - 176, 74, 150, 96);
        TxtMid(g, Lang.T("这台电脑", "This PC"), F7B, new Rectangle(pc.X, 44, pc.Width, 20), Theme.Text);
        DrawMonitor(g, pc);

        // 数据线：从手机右侧到电脑左侧的一段带插头的线
        int cy = 150;
        using (var pen = new Pen(Theme.Accent, 3f))
            g.DrawCurve(pen, new[]
            {
                new Point(phone.Right - 2, cy),
                new Point((phone.Right + pc.X) / 2, cy + 26),
                new Point(pc.X + 6, cy),
            });
        FillRound(g, new Rectangle(phone.Right - 8, cy - 5, 12, 10), 2, Theme.AccentStrong);
        FillRound(g, new Rectangle(pc.X - 2, cy - 5, 12, 10), 2, Theme.AccentStrong);
        string warn = Lang.T("用数据线（不是只能充电的线）；台式机插机箱后面", "Use a data cable (not charge-only); on a desktop use a rear port");
        FillRound(g, new Rectangle(18, h - 40, w - 36, 26), 12, Color.FromArgb(52, 45, 34), Color.FromArgb(110, 88, 52));
        TxtMid(g, warn, F7B, new Rectangle(18, h - 40, w - 36, 26), Theme.Warn);
    }

    /// <summary>安卓②：设置里打开开发者选项 + USB 调试。</summary>
    private static void DrawDevOptions(Graphics g, int w, int h)
    {
        var scr = new Rectangle(22, 20, w - 44, h - 40);
        FillRound(g, scr, 12, Color.FromArgb(36, 40, 47), Theme.Line);
        Txt(g, Lang.T("设置", "Settings"), F8B, new Rectangle(scr.X + 14, scr.Y + 10, scr.Width - 28, 22), Theme.Text, FlagsLeft);
        Line(g, Theme.Line, 1f, new Point(scr.X + 12, scr.Y + 38), new Point(scr.Right - 12, scr.Y + 38));

        int rx = scr.X + 14, rw = scr.Width - 28, rh = 34, gap = 8;
        int y = scr.Y + 48;

        // 关于本机 → 连点版本号 7 下
        var r1 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r1, 6, Theme.FieldBack, Theme.Line);
        Badge(g, r1.X + 8, r1.Y + 6, 22, "1");
        Txt(g, Lang.T("关于本机 → 连点「版本号」7 下", "About → tap \"Build number\" 7 times"), F7B,
            new Rectangle(r1.X + 36, r1.Y, r1.Width - 44, rh), Theme.Text, FlagsLeft);
        y += rh + gap;

        // 开发者选项
        var r2 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r2, 6, Theme.FieldBack, Theme.Line);
        Txt(g, Lang.T("开发者选项", "Developer options"), F8, new Rectangle(r2.X + 14, r2.Y, r2.Width - 28, rh), Theme.Text, FlagsLeft);
        TxtMid(g, Lang.T("返回", "Back"), F7, new Rectangle(r2.X + 6, scr.Y + 8, 40, 22), Theme.TextDim);
        y += rh + gap;

        // USB 调试（打开，高亮）
        var r3 = new Rectangle(rx, y, rw, rh);
        FillRound(g, r3, 6, Color.FromArgb(40, Theme.AccentStrong), Theme.Accent);
        Badge(g, r3.X + 8, r3.Y + 6, 22, "2");
        Txt(g, Lang.T("USB 调试", "USB debugging"), F8B, new Rectangle(r3.X + 36, r3.Y, r3.Width - 36 - 54, rh), Color.White, FlagsLeft);
        var tg = new Rectangle(r3.Right - 12 - 40, r3.Y + (rh - 20) / 2, 40, 20);
        FillRound(g, tg, 10, Theme.Value);
        using (var knob = new SolidBrush(Color.White)) g.FillEllipse(knob, tg.Right - 20, tg.Y + 2, 16, 16);
        y += rh + gap;
        Txt(g, Lang.T("（开通无线调试也要先把 USB 调试打开）", "(wireless debugging also needs USB debugging on first)"), F7,
            new Rectangle(rx, y, rw, 20), Theme.TextDim, FlagsLeft);
    }

    /// <summary>安卓③：掌机弹「允许 USB 调试吗？」→ 勾一律允许 → 允许。</summary>
    private static void DrawAllowUsbDebug(Graphics g, int w, int h)
    {
        var dlg = new Rectangle(30, 26, w - 60, h - 52);
        FillRound(g, dlg, 12, Color.FromArgb(38, 42, 50), Theme.ButtonBorder);
        Txt(g, Lang.T("允许 USB 调试吗？", "Allow USB debugging?"), F9B,
            new Rectangle(dlg.X + 18, dlg.Y + 14, dlg.Width - 36, 24), Theme.Text, FlagsLeft);
        Txt(g, Lang.T("这台电脑将可以完全控制你的设备。", "This computer will have full control over your device."), F7,
            new Rectangle(dlg.X + 18, dlg.Y + 44, dlg.Width - 36, 18), Theme.TextDim, FlagsLeft);
        Txt(g, "SHA-256: 3C:1A:...:9F", F7, new Rectangle(dlg.X + 18, dlg.Y + 64, dlg.Width - 36, 18), Theme.Accent, FlagsLeft);

        // 一律允许勾选
        var cb = new Rectangle(dlg.X + 18, dlg.Y + 92, 16, 16);
        CheckMark(g, cb.X, cb.Y, 16);
        Txt(g, Lang.T("一律允许使用这台计算机", "Always allow from this computer"), F8,
            new Rectangle(cb.Right + 8, cb.Y - 2, dlg.Width - 60, 20), Theme.Text, FlagsLeft);

        int by = dlg.Bottom - 16 - 32;
        var cancel = new Rectangle(dlg.Right - 18 - 84 - 8 - 72, by, 72, 32);
        FillRound(g, cancel, 6, Theme.ControlBack, Theme.ButtonBorder);
        TxtMid(g, Lang.T("取消", "Cancel"), F8B, cancel, Theme.Text);
        var allow = new Rectangle(dlg.Right - 18 - 84, by, 84, 32);
        FillRound(g, allow, 6, Theme.AccentStrong, Theme.Accent);
        TxtMid(g, Lang.T("允许", "Allow"), F8B, allow, Color.White);
        DrawCursor(g, allow.Right - 30, allow.Bottom - 14, 1.15f);
    }

    /// <summary>安卓④：无线调试 / tcpip——掌机屏上的 IP:端口，端口每次会变。</summary>
    private static void DrawWirelessDebug(Graphics g, int w, int h)
    {
        var phone = new Rectangle(30, 24, 150, h - 48);
        DrawPhone(g, phone, true);
        var scr = Rectangle.Inflate(phone, -12, -18);
        Txt(g, Lang.T("无线调试", "Wireless debugging"), F7B,
            new Rectangle(scr.X + 4, scr.Y + 6, scr.Width - 8, 16), Color.White, FlagsLeft);
        var addr = new Rectangle(scr.X + 4, scr.Y + 30, scr.Width - 8, 34);
        FillRound(g, addr, 5, Color.FromArgb(20, Theme.Accent), Theme.Accent);
        Txt(g, "IP 地址与端口", F7, new Rectangle(addr.X + 6, addr.Y + 3, addr.Width - 12, 14), Theme.TextDim, FlagsLeft);
        Txt(g, "192.168.1.23:37815", F8B, new Rectangle(addr.X + 6, addr.Y + 16, addr.Width - 12, 16), Color.White, FlagsLeft);

        int rx = phone.Right + 24, rw = w - rx - 20;
        TxtMid(g, Lang.T("同一个路由器（5G 更稳）", "Same router (5 GHz is steadier)"), F8B,
            new Rectangle(rx, 30, rw, 20), Theme.Text);
        (string t, Color c)[] rows =
        {
            (Lang.T("最快：插线让程序自动开通", "Fastest: plug in and let the app enable it"), Theme.Value),
            (Lang.T("或开发者选项 → 无线调试 打开", "Or enable Wireless debugging in Developer options"), Theme.Text),
            (Lang.T("端口每次重连都会变", "The port changes on every reconnect"), Theme.Warn),
        };
        int iy = 66;
        foreach (var (t, c) in rows)
        {
            using (var b = new SolidBrush(c)) g.FillEllipse(b, rx, iy + 4, 10, 10);
            Txt(g, t, F8, new Rectangle(rx + 18, iy, rw - 18, 46), Theme.Text, FlagsWrapLeftTop);
            iy += 54;
        }
    }

    /// <summary>安卓⑤：在弹窗列表里选设备（或填地址），点「连接」。</summary>
    private static void DrawPcConnectGeneric(Graphics g, int w, int h)
    {
        var win = new Rectangle(20, 20, w - 40, h - 40);
        FillRound(g, win, 10, Theme.WindowBack, Theme.ButtonBorder);
        Txt(g, Lang.T("连接掌机", "Connect device"), F9B, new Rectangle(win.X + 16, win.Y + 10, win.Width - 32, 24), Theme.Text, FlagsLeft);
        Txt(g, Lang.T("在列表里点一下它，再点右下角「连接」", "Select it in the list, then click Connect at bottom right"), F7,
            new Rectangle(win.X + 16, win.Y + 36, win.Width - 32, 18), Theme.TextDim, FlagsLeft);

        var list = new Rectangle(win.X + 16, win.Y + 60, win.Width - 32, 58);
        FillRound(g, list, 6, Theme.FieldBack, Theme.Line);
        var row = new Rectangle(list.X + 4, list.Y + 4, list.Width - 8, list.Height - 8);
        FillRound(g, row, 5, Color.FromArgb(40, Theme.Accent), Color.FromArgb(160, Theme.Accent));
        using (var db = new SolidBrush(Theme.Value)) g.FillEllipse(db, row.X + 12, row.Y + row.Height / 2 - 4, 8, 8);
        Txt(g, "AYANEO Pocket (device)", F8B, new Rectangle(row.X + 28, row.Y, row.Width - 34, row.Height), Color.White, FlagsLeft);

        Txt(g, Lang.T("地址（可手填）", "Address (optional)"), F7, new Rectangle(win.X + 16, win.Y + 128, 120, 18), Theme.TextDim, FlagsLeft);
        var field = new Rectangle(win.X + 16, win.Y + 148, 160, 30);
        FillRound(g, field, 5, Theme.FieldBack, Theme.Line);
        Txt(g, "192.168.1.23:5555", F7, new Rectangle(field.X + 8, field.Y, field.Width - 16, field.Height), Theme.TextDim, FlagsLeft);

        int by = win.Bottom - 14 - 30;
        var rb = new Rectangle(win.Right - 16 - 92 - 10 - 96, by, 96, 30);
        FillRound(g, rb, 6, Theme.ControlBack, Theme.ButtonBorder);
        TxtMid(g, Lang.T("重新搜索", "Refresh"), F7, rb, Theme.Text);
        var btn = new Rectangle(win.Right - 16 - 92, by, 92, 30);
        FillRound(g, btn, 6, Theme.AccentStrong, Theme.Accent);
        TxtMid(g, Lang.T("连接", "Connect"), F8B, btn, Color.White);
        DrawCursor(g, btn.Right - 34, btn.Bottom - 14, 1.15f);
    }

    /// <summary>安卓⑥：连上了 —— 画面 + 底部状态栏。</summary>
    private static void DrawAndroidConnected(Graphics g, int w, int h)
    {
        var win = new Rectangle(18, 18, w - 36, h - 36);
        FillRound(g, win, 10, Theme.WindowBack, Theme.ButtonBorder);
        Txt(g, "MuMu Link", F7B, new Rectangle(win.X + 12, win.Y + 4, 140, 18), Theme.Accent, FlagsLeft);
        int brandW = TextRenderer.MeasureText("MuMu Link", F7B).Width;
        Txt(g, Lang.T("连接   画面   声音   关于", "Connect   Picture   Sound   About"), F7,
            new Rectangle(win.X + 20 + brandW, win.Y + 4, win.Width - brandW - 34, 18), Theme.TextDim, FlagsLeft);
        Line(g, Theme.Line, 1f, new Point(win.X, win.Y + 26), new Point(win.Right, win.Y + 26));

        var pic = new Rectangle(win.X + 1, win.Y + 27, win.Width - 2, win.Height - 27 - 20);
        using (var lg = new LinearGradientBrush(pic, Color.FromArgb(40, 90, 126), Color.FromArgb(18, 34, 52), LinearGradientMode.Vertical))
            g.FillRectangle(lg, pic);
        using (var gr = new SolidBrush(Color.FromArgb(58, 126, 92)))
            g.FillRectangle(gr, pic.X, pic.Y + pic.Height - 26, pic.Width, 26);
        using (var yl = new SolidBrush(Color.FromArgb(220, 178, 72)))
        {
            g.FillRectangle(yl, pic.X + 34, pic.Y + pic.Height - 46, 18, 18);
            g.FillRectangle(yl, pic.X + 52, pic.Y + pic.Height - 46, 18, 18);
        }
        using (var rd = new SolidBrush(Color.FromArgb(226, 92, 86)))
            g.FillEllipse(rd, pic.X + pic.Width - 80, pic.Y + 36, 26, 26);

        int cw = Math.Min(pic.Width - 40, 300), ch = 64;
        var card = new Rectangle(pic.X + (pic.Width - cw) / 2, pic.Y + (pic.Height - ch) / 2, cw, ch);
        FillRound(g, card, 10, Color.FromArgb(238, 26, 30, 38), Color.FromArgb(120, 96, 106, 122));
        TxtMid(g, Lang.T("已连接，画面和声音都来了", "Connected — video and audio are live"), F9B,
            new Rectangle(card.X + 8, card.Y + 10, card.Width - 16, 24), Color.White);
        TxtMid(g, Lang.T("可以拔线了；鼠标键盘直接操作掌机", "You can unplug the cable; mouse and keyboard control the device"), F7,
            new Rectangle(card.X + 6, card.Y + 38, card.Width - 12, 16), Theme.Value);

        Txt(g, "FPS 60 · " + Lang.T("已连接掌机", "Connected to device"), F7,
            new Rectangle(win.X + 10, win.Bottom - 20, win.Width - 20, 18), Theme.TextDim, FlagsLeft);
    }

    /// <summary>安卓 TV④：电视上打开 MuMuLink 接收端，列表里点一下掌机，再点「连接」。</summary>
    private static void DrawTvPick(Graphics g, int w, int h)
    {
        // 电视：16:9 宽屏机身 + 底座
        int tvW = Math.Min(w - 76, 348);
        int tvH = (int)Math.Round(tvW * 9 / 16.0) + 20;   // 屏幕 16:9 + 下边框
        var tv = new Rectangle((w - tvW) / 2, 14, tvW, tvH);
        int standH = Math.Max(14, h - tv.Bottom - 12);
        FillRound(g, new Rectangle(w / 2 - 9, tv.Bottom - 1, 18, standH - 4), 2, Theme.ButtonBorder);
        FillRound(g, new Rectangle(w / 2 - 44, tv.Bottom + standH - 6, 88, 6), 3, Theme.ButtonBorder);
        FillRound(g, tv, 8, Color.FromArgb(44, 50, 60), Theme.ButtonBorder, 1.2f);
        using (var led = new SolidBrush(Color.FromArgb(111, 211, 154)))
            g.FillEllipse(led, tv.X + tv.Width / 2 - 2, tv.Bottom - 11, 4, 4);

        var scr = new Rectangle(tv.X + 7, tv.Y + 7, tv.Width - 14, tv.Height - 7 - 16);
        FillRound(g, scr, 4, Color.FromArgb(20, 24, 31), Color.FromArgb(52, 60, 74));

        // 接收端标题 + 右上角 Wi-Fi 信号
        Txt(g, Lang.T("MuMuLink 接收端", "MuMuLink Receiver"), F8B,
            new Rectangle(scr.X + 12, scr.Y + 8, scr.Width - 44, 20), Theme.Accent, FlagsLeft);
        int wx = scr.Right - 24, wy = scr.Y + 20;
        for (int i = 1; i <= 3; i++)
        {
            using var pen = new Pen(Theme.Value, 1.5f);
            g.DrawArc(pen, wx - i * 4.5f, wy - i * 4.5f, i * 9f, i * 9f, 225, 90);
        }

        // 设备列表：一行选中（掌机），一行未选中
        int listY = scr.Y + 32, rowH = 25;
        var list = new Rectangle(scr.X + 12, listY, scr.Width - 24, rowH * 2 + 6);
        FillRound(g, list, 5, Theme.FieldBack, Theme.Line);
        (string label, bool sel)[] rows =
        {
            ("AYANEO Pocket · 192.168.0.105:5555", true),
            ("XiaoXin Pad · 192.168.0.112:5555", false),
        };
        for (int i = 0; i < rows.Length; i++)
        {
            var row = new Rectangle(list.X + 3, list.Y + 3 + i * rowH, list.Width - 6, rowH - 2);
            if (rows[i].sel) FillRound(g, row, 4, Color.FromArgb(40, Theme.Accent), Color.FromArgb(160, Theme.Accent));
            using (var db = new SolidBrush(rows[i].sel ? Theme.Value : Color.FromArgb(110, 118, 130)))
                g.FillEllipse(db, row.X + 9, row.Y + row.Height / 2 - 3, 6, 6);
            Txt(g, rows[i].label, rows[i].sel ? F7B : F7, new Rectangle(row.X + 21, row.Y, row.Width - 25, row.Height),
                rows[i].sel ? Color.White : Theme.TextDim, FlagsLeft);
        }

        Txt(g, Lang.T("列表每 4 秒自动刷新", "List refreshes every 4 seconds"), F7,
            new Rectangle(scr.X + 12, list.Bottom + 6, scr.Width - 24, 18), Theme.TextDim, FlagsLeft);

        // 右下角「连接」按钮 + 鼠标光标
        int bw = 76, bh = 26;
        var btn = new Rectangle(scr.Right - 12 - bw, scr.Bottom - 10 - bh, bw, bh);
        FillRound(g, btn, 6, Theme.AccentStrong, Theme.Accent);
        TxtMid(g, Lang.T("连接", "Connect"), F8B, btn, Color.White);
        DrawCursor(g, btn.Right - 30, btn.Bottom - 13, 1.15f);
    }

    // ---------------- 小部件 ----------------

    /// <summary>
    /// Switch 整机小图：红蓝 Joy-Con（渐变 + 圆角）+ 黑色机身 + 亮着的屏幕（简化游戏画面 + 玻璃反光）。
    /// 比纯色色块更像真机；尺寸都由 b 推算，160×72 和 200×108 两种尺寸都能用。
    /// </summary>
    private static void DrawSwitchMini(Graphics g, Rectangle b, bool lit)
    {
        int h = b.Height;
        int joy = Math.Max(16, (int)Math.Round(b.Width * 0.135));
        int midW = b.Width - joy * 2;
        int rad = Math.Max(6, h / 7);

        // 机身投影
        using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
        using (var sp = RRect(new Rectangle(b.X, b.Y + 2, b.Width, h), rad))
            g.FillPath(shadow, sp);

        // 左右 Joy-Con：渐变圆角块，内侧被机身盖住，只露出外侧圆角
        var leftArea = new Rectangle(b.X, b.Y, joy + rad, h);
        var rightArea = new Rectangle(b.Right - joy - rad, b.Y, joy + rad, h);
        using (var lp = RRect(leftArea, rad))
        using (var lg = new LinearGradientBrush(leftArea, Color.FromArgb(255, 98, 110), Color.FromArgb(222, 44, 62), LinearGradientMode.ForwardDiagonal))
            g.FillPath(lg, lp);
        using (var rp = RRect(rightArea, rad))
        using (var lg = new LinearGradientBrush(rightArea, Color.FromArgb(28, 214, 240), Color.FromArgb(0, 158, 198), LinearGradientMode.ForwardDiagonal))
            g.FillPath(lg, rp);

        // 中间机身 + 屏幕黑边
        int cRad = Math.Max(2, rad / 3);
        var mid = new Rectangle(b.X + joy - 1, b.Y, midW + 2, h);
        FillRound(g, mid, cRad, Color.FromArgb(30, 33, 38), Color.FromArgb(74, 80, 92));
        var bezel = new Rectangle(mid.X + 3, mid.Y + 4, mid.Width - 6, mid.Height - 8);
        FillRound(g, bezel, 3, Color.FromArgb(10, 12, 15));
        var scr = Rectangle.Inflate(bezel, -2, -2);
        if (scr.Width > 10 && scr.Height > 10)
        {
            using var scrPath = RRect(scr, 2);
            var saved = g.Save();
            g.SetClip(scrPath, CombineMode.Intersect);
            if (lit)
            {
                // 简化游戏画面：蓝天渐变 + 太阳 + 云 + 两层山 + 草地
                using (var sky = new LinearGradientBrush(scr, Color.FromArgb(74, 160, 232), Color.FromArgb(198, 228, 248), LinearGradientMode.Vertical))
                    g.FillRectangle(sky, scr);
                int sr = Math.Max(5, scr.Height / 6);
                using (var sun = new SolidBrush(Color.FromArgb(255, 228, 140)))
                    g.FillEllipse(sun, scr.Right - sr * 2 - 3, scr.Y + 3, sr * 2, sr * 2);
                using (var cloud = new SolidBrush(Color.FromArgb(190, 255, 255, 255)))
                {
                    g.FillEllipse(cloud, scr.X + scr.Width / 5, scr.Y + scr.Height / 5, sr * 2 + 4, sr);
                    g.FillEllipse(cloud, scr.X + scr.Width / 5 + sr, scr.Y + scr.Height / 5 - sr / 2, sr * 2, sr);
                }
                using (var far = new SolidBrush(Color.FromArgb(108, 158, 132)))
                {
                    g.FillPolygon(far, new[]
                    {
                        new Point(scr.X - 2, scr.Bottom - scr.Height / 3),
                        new Point(scr.X + scr.Width / 3, scr.Y + scr.Height / 2),
                        new Point(scr.X + scr.Width * 2 / 3, scr.Bottom - scr.Height / 3),
                    });
                }
                using (var near = new SolidBrush(Color.FromArgb(56, 152, 92)))
                {
                    g.FillPolygon(near, new[]
                    {
                        new Point(scr.X - 2, scr.Bottom - scr.Height / 5),
                        new Point(scr.X + scr.Width / 2, scr.Bottom - scr.Height / 2),
                        new Point(scr.Right + 2, scr.Bottom - scr.Height / 5),
                    });
                    g.FillRectangle(near, scr.X, scr.Bottom - scr.Height / 5, scr.Width, scr.Height / 5);
                }
            }
            else
            {
                using var off = new SolidBrush(Color.FromArgb(22, 26, 32));
                g.FillRectangle(off, scr);
            }
            // 玻璃反光：右上到左下的淡白斜带 + 底部轻微高光
            using (var gloss = new SolidBrush(Color.FromArgb(lit ? 24 : 12, 255, 255, 255)))
            {
                g.FillPolygon(gloss, new[]
                {
                    new Point(scr.X + scr.Width / 7, scr.Y),
                    new Point(scr.X + scr.Width / 3, scr.Y),
                    new Point(scr.X + scr.Width / 12, scr.Bottom),
                    new Point(scr.X, scr.Bottom),
                });
            }
            g.Restore(saved);
            using var rim = new Pen(Color.FromArgb(40, 255, 255, 255), 1f);
            g.DrawPath(rim, scrPath);
        }

        // Joy-Con 细节：左 = 上方摇杆 + 下方十字键；右 = 上方 ABXY + 下方摇杆
        int stickD = Math.Max(6, (int)(joy * 0.42));
        int bd = Math.Max(3, (int)(stickD * 0.36f));
        int lx = b.X + joy / 2;
        int rx = b.Right - joy + joy / 2;

        void Stick(int cx, int cy)
        {
            var r = new Rectangle(cx - stickD / 2, cy - stickD / 2, stickD, stickD);
            using (var sb = new SolidBrush(Color.FromArgb(34, 34, 40))) g.FillEllipse(sb, r);
            using (var ring = new Pen(Color.FromArgb(96, 98, 108), 1f)) g.DrawEllipse(ring, r);
            using (var cap = new SolidBrush(Color.FromArgb(86, 90, 100)))
                g.FillEllipse(cap, Rectangle.Inflate(r, -stickD / 3, -stickD / 3));
        }

        void Dots(int cx, int cy)
        {
            int off = stickD / 2;
            using var db = new SolidBrush(Color.FromArgb(36, 34, 40));
            g.FillEllipse(db, cx - bd / 2, cy - off - bd / 2, bd, bd);
            g.FillEllipse(db, cx - bd / 2, cy + off - bd / 2, bd, bd);
            g.FillEllipse(db, cx - off - bd / 2, cy - bd / 2, bd, bd);
            g.FillEllipse(db, cx + off - bd / 2, cy - bd / 2, bd, bd);
        }

        Stick(lx, b.Y + h / 4);
        Dots(lx, b.Y + h * 3 / 4);
        Dots(rx, b.Y + h / 4);
        Stick(rx, b.Y + h * 3 / 4);
    }

    /// <summary>安卓掌机/手机小图：圆角机身 + 亮屏（简化画面）+ 顶部听筒。尺寸由 b 推算。</summary>
    private static void DrawPhone(Graphics g, Rectangle b, bool lit)
    {
        using (var shadow = new SolidBrush(Color.FromArgb(70, 0, 0, 0)))
        using (var sp = RRect(new Rectangle(b.X, b.Y + 2, b.Width, b.Height), 14))
            g.FillPath(shadow, sp);

        FillRound(g, b, 14, Color.FromArgb(30, 33, 38), Color.FromArgb(80, 86, 98), 1.2f);
        int notch = Math.Max(14, b.Width / 4);
        FillRound(g, new Rectangle(b.X + b.Width / 2 - notch / 2, b.Y + 6, notch, 4), 2, Color.FromArgb(60, 64, 74));
        var scr = new Rectangle(b.X + 6, b.Y + 14, b.Width - 12, b.Height - 24);
        if (scr.Width > 8 && scr.Height > 8)
        {
            using var p = RRect(scr, 4);
            if (lit)
            {
                var saved = g.Save(); g.SetClip(p, CombineMode.Intersect);
                using (var sky = new LinearGradientBrush(scr, Color.FromArgb(60, 120, 190), Color.FromArgb(24, 44, 74), LinearGradientMode.Vertical))
                    g.FillRectangle(sky, scr);
                using (var tile = new SolidBrush(Color.FromArgb(60, 255, 255, 255)))
                {
                    g.FillRectangle(tile, scr.X + 8, scr.Y + 10, scr.Width - 16, 14);
                    g.FillRectangle(tile, scr.X + 8, scr.Y + 30, (scr.Width - 20) / 2, 22);
                    g.FillRectangle(tile, scr.X + 12 + (scr.Width - 20) / 2, scr.Y + 30, (scr.Width - 20) / 2, 22);
                }
                g.Restore(saved);
            }
            else { using var off = new SolidBrush(Color.FromArgb(22, 26, 32)); g.FillRectangle(off, scr); }
            using var rim = new Pen(Color.FromArgb(40, 255, 255, 255), 1f); g.DrawPath(rim, p);
        }
    }

    private static void DrawMonitor(Graphics g, Rectangle rc)
    {
        const int standH = 16;
        var scr = new Rectangle(rc.X, rc.Y, rc.Width, rc.Height - standH);
        FillRound(g, scr, 6, Color.FromArgb(44, 50, 60), Theme.ButtonBorder);
        var inner = Rectangle.Inflate(scr, -5, -5);
        if (inner.Width > 10 && inner.Height > 10)
        {
            using var lg = new LinearGradientBrush(inner, Color.FromArgb(44, 92, 150), Color.FromArgb(24, 40, 64), LinearGradientMode.Vertical);
            using var p = RRect(inner, 3);
            g.FillPath(lg, p);
        }
        FillRound(g, new Rectangle(rc.X + rc.Width / 2 - 7, scr.Bottom, 14, standH - 5), 2, Theme.ButtonBorder);
        FillRound(g, new Rectangle(rc.X + rc.Width / 2 - 28, rc.Bottom - 6, 56, 6), 3, Theme.ButtonBorder);
    }

    private static void ArrowDown(Graphics g, Point a, Point b)
    {
        Line(g, Theme.Accent, 1.8f, a, b);
        using var br = new SolidBrush(Theme.Accent);
        g.FillPolygon(br, new[] { new Point(b.X, b.Y + 4), new Point(b.X - 5, b.Y - 4), new Point(b.X + 5, b.Y - 4) });
    }

    private static void DrawCursor(Graphics g, int x, int y, float s = 1f)
    {
        PointF[] pts =
        {
            new(0, 0), new(0, 17), new(4.5f, 13), new(7.5f, 19.5f),
            new(10.5f, 18), new(7.5f, 11.5f), new(12.5f, 11.5f),
        };
        for (int i = 0; i < pts.Length; i++) pts[i] = new PointF(x + pts[i].X * s, y + pts[i].Y * s);
        using var fill = new SolidBrush(Color.White);
        using var edge = new Pen(Color.FromArgb(20, 22, 26), 1.4f);
        g.FillPolygon(fill, pts);
        g.DrawPolygon(edge, pts);
    }

    private static void Badge(Graphics g, int x, int y, int d, string text)
    {
        var r = new Rectangle(x, y, d, d);
        using var b = new SolidBrush(Theme.AccentStrong);
        g.FillEllipse(b, r);
        TxtMid(g, text, F7B, r, Color.White);
    }

    private static void CheckMark(Graphics g, int x, int y, int d)
    {
        var r = new Rectangle(x, y, d, d);
        FillRound(g, r, 3, Theme.AccentStrong, Theme.Accent);
        Line(g, Color.White, 1.8f,
            new Point(x + 3, y + d / 2), new Point(x + d / 2 - 1, y + d - 4), new Point(x + d - 3, y + 3));
    }

    private static void Pill(Graphics g, Rectangle r, string text, Color bg, Color fg)
    {
        FillRound(g, r, r.Height / 2, bg);
        TxtMid(g, text, F7B, r, fg);
    }

    private static GraphicsPath ShieldPath(Rectangle r)
    {
        var p = new GraphicsPath();
        int midX = r.X + r.Width / 2;
        p.AddLines(new[]
        {
            new Point(midX, r.Y),
            new Point(r.Right, r.Y + r.Height / 5),
            new Point(r.Right, r.Y + r.Height * 3 / 5),
            new Point(midX, r.Bottom),
            new Point(r.X, r.Y + r.Height * 3 / 5),
            new Point(r.X, r.Y + r.Height / 5),
        });
        p.CloseFigure();
        return p;
    }

    private static GraphicsPath RRect(Rectangle r, int rad) => Theme.RoundedPath(r, rad);

    private static void FillRound(Graphics g, Rectangle r, int rad, Color fill, Color? border = null, float bw = 1f)
    {
        using var p = RRect(r, rad);
        using var b = new SolidBrush(fill);
        g.FillPath(b, p);
        if (border is { } bc)
        {
            using var pen = new Pen(bc, bw);
            g.DrawPath(pen, p);
        }
    }

    private static void Line(Graphics g, Color c, float width, params Point[] pts)
    {
        if (pts.Length < 2) return;
        using var pen = new Pen(c, width);
        g.DrawLines(pen, pts);
    }

    private static void Txt(Graphics g, string s, Font f, Rectangle r, Color c, TextFormatFlags flags) =>
        TextRenderer.DrawText(g, s, f, r, c, flags);

    private static void TxtMid(Graphics g, string s, Font f, Rectangle r, Color c) =>
        TextRenderer.DrawText(g, s, f, r, c,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
}
