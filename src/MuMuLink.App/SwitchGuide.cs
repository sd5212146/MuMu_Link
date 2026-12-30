using System.Drawing.Drawing2D;
using MuMuLink.Core.Switch;

namespace MuMuLink.App;

/// <summary>
/// 图文教程本体（11 步：Switch 端 6 步 + 电脑端 5 步），内嵌在「连接 Switch」弹窗上半部分：
/// 进度条 + 左边示意图右边看字 + 提示框 + 电脑端第 3 步（总第 9 步）的防火墙一键放行
/// + 底部「上一步 / 下一步」。宽度固定 852，高度取所有步骤里最高的一步（翻页不跳动），
/// 所有文字按当前字体实测换行高度（高 DPI 不截断）。
/// 最后一步的主按钮：构造时给了完成文案 → 点它触发 Completed；没给（内嵌）→ 变成灰掉的「已经是最后一步」。
/// </summary>
internal sealed class SwitchGuideView : Panel
{
    private sealed record Step(GuideArtKind Art, string TitleZh, string TitleEn,
        string BodyZh, string BodyEn, string TipZh = "", string TipEn = "", bool FirewallAction = false);

    private static readonly Step[] Steps =
    {
        new(GuideArtKind.SdCard,
            "把 SysDVR 装进 Switch", "Install SysDVR on the Switch",
            "① 用读卡器把 Switch 内存卡插到电脑；\n② 把 SysDVR.zip 解压到内存卡根目录（不是子文件夹）；\n③ 插回内存卡，装完重启一次 Switch。",
            "1) Put the Switch SD card into your PC with a card reader;\n2) Extract SysDVR.zip to the SD card root (not a subfolder);\n3) Put the card back and reboot the Switch once.",
            "解压后多出 atmosphere 和 switch 两个文件夹：atmosphere 是后台服务，switch 里是「SysDVR 设置」——它在 hbmenu（自制程序菜单）里，第 3 步教你怎么进。",
            "Extracting adds two folders: atmosphere (the background service) and switch (\"SysDVR Settings\"). The settings app lives in hbmenu (the homebrew menu); step 3 shows how to open it."),
        new(GuideArtKind.RebootWait,
            "重启后等 20~30 秒", "Wait 20-30 seconds after rebooting",
            "开机后 SysDVR 后台服务要 20~30 秒才起来。\n这期间打开「SysDVR 设置」可能显示「无法连接到 SysDVR」——不是装坏了，再等等。",
            "After boot the SysDVR background service needs 20-30 seconds to start.\nOpening SysDVR Settings too early may show \"Cannot connect to SysDVR\" — it is not broken, just wait.",
            "「SysDVR 设置」在第 3 步的 hbmenu 里打开。等了半分钟还是连不上服务：先点它提示里的「Try to start SysDVR」；不行就彻底重启 Switch；还不行说明 Atmosphere 太旧，要先更新 Atmosphere。",
            "Open \"SysDVR Settings\" from hbmenu (step 3). If it still cannot reach the service after half a minute: tap \"Try to start SysDVR\"; if that fails, reboot the Switch again; if it still fails your Atmosphere is too old and needs an update first."),
        new(GuideArtKind.HbMenu,
            "进入 hbmenu，打开「SysDVR 设置」", "Open SysDVR Settings from hbmenu",
            "「SysDVR 设置」不在游戏列表里，要在 hbmenu（自制程序菜单）里打开：\n① 按住 Switch 的 R 键不松手；\n② 点一下桌面底部的「相册」；\n③ 进了 hbmenu 再松开 R 键，找到「SysDVR 设置」点开。",
            "SysDVR Settings is opened from hbmenu (the homebrew menu), not the game list:\n1) Hold the R button on the Switch;\n2) Tap the Album icon on the home bar;\n3) Release R once hbmenu opens, then open \"SysDVR Settings\".",
            "如果 Switch 桌面上已经有一个「SysDVR 设置」图标，直接点它也行，不用进 hbmenu。以后装 DVR 补丁也是在这里打开它。",
            "If a \"SysDVR Settings\" icon already shows on the home menu, just tap it — no hbmenu needed. You will also open it here to install DVR patches later."),
        new(GuideArtKind.TcpBridge,
            "在 Switch 上切到「TCP 桥接」", "Switch SysDVR to TCP Bridge mode",
            "① 在「SysDVR 设置」里点「TCP 桥接」；\n② 想以后开机都保持：再点「启动时将当前模式设置为默认值」；\n③ 点「保存并退出」。",
            "1) Open SysDVR Settings and tap \"TCP Bridge\";\n2) To keep it after reboots, also tap \"Set current mode as default\";\n3) Tap \"Save and exit\".",
            "一定要是「TCP 桥接」。选 USB 或简单网络模式（RTSP）都连不上。",
            "It must be TCP Bridge. USB and Simple network mode (RTSP) will not connect."),
        new(GuideArtKind.Wifi,
            "Switch 和电脑连同一个 Wi-Fi", "Put the Switch and the PC on the same Wi-Fi",
            "Switch 和电脑要连同一个路由器（Switch 用 5G Wi-Fi 更稳）。",
            "Both the Switch and this PC must connect to the same router (5 GHz is more stable for the Switch).",
            "电脑开着 VPN 的话先关掉；路由器别开「访客网络 / AP 隔离」，否则两台设备互相看不到。",
            "Turn off any VPN on the PC; do not use guest network or AP isolation on the router, or the two devices cannot see each other."),
        new(GuideArtKind.PlayGame,
            "打开一个游戏", "Launch a game",
            "SysDVR 只录游戏画面：进到游戏里，画面和声音才会传到电脑。\nSwitch 桌面、相册、系统菜单不会投。",
            "SysDVR only captures games: video and sound come through once you are inside a game.\nThe home menu, album and system menus are never captured.",
            "以后 Switch 回到桌面、游戏暂停时画面会停住并出现提示；回到游戏就自动恢复，不用重连。\n个别游戏（如机战V）没开录屏权限，连上了也一直没画面：在 hbmenu 里打开「SysDVR 设置」→ 装 DVR 补丁（dvr-patches）→ 重新进游戏。",
            "Later, if the Switch returns to the home menu or pauses the game, the picture stops and MuMuLink shows a hint; go back to the game and it resumes automatically.\nA few games (e.g. Super Robot Wars V) have screen recording off and never show a picture: open \"SysDVR Settings\" from hbmenu → install the DVR patches (dvr-patches) → relaunch the game."),
        new(GuideArtKind.PcMenu,
            "电脑上打开 MuMuLink", "Open MuMuLink on the PC",
            "在 MuMuLink 顶部菜单点「连接 → 连接 Switch」。\n这份图文教程就在弹窗上半部分，翻着看就行；下半部分是搜索和连接。",
            "In the top menu click \"Connect → Connect Switch\".\nThis guide is shown right inside the dialog — flip through it; the lower half is for searching and connecting."),
        new(GuideArtKind.PcSearch,
            "等它自动搜到，再点「连接」", "Wait for it to appear, then click Connect",
            "弹窗下半部分会自动列出同一个 Wi-Fi 里的 Switch。\n点一下搜到的那台，再点右下角蓝色的「连接」（直接双击也行）。",
            "The lower half of the dialog lists Switches on the same Wi-Fi.\nClick the one found, then click the blue \"Connect\" button at bottom right (or just double-click it).",
            "连上后就能看到游戏画面、听到声音。",
            "Once connected you see the game picture and hear the sound."),
        new(GuideArtKind.PcFirewall,
            "放行防火墙（搜不到多半是它）", "Allow in the firewall (the usual reason nothing is found)",
            "Windows 防火墙默认会拦住局域网的自动搜索（UDP 19999），表现是「搜不到 Switch，但手填 IP 能连」。\n点下面的按钮，在弹出的管理员确认窗口里点「是」，就能自动放行。",
            "Windows Firewall blocks LAN auto-discovery (UDP 19999) by default, which looks like \"no Switch found, but typing the IP works\".\nClick the button below and choose \"Yes\" in the administrator prompt to allow it automatically.",
            "不想放行也可以跳过：下一步教你怎么手填 IP 直连。",
            "You can skip this: the next step shows how to connect by typing the IP directly.",
            FirewallAction: true),
        new(GuideArtKind.PcManualIp,
            "还是搜不到？直接填 IP", "Still not found? Type the IP directly",
            "在 Switch 上看 IP：设置 → 互联网 → 互联网设置（SysDVR 设置第一行的 rtsp://IP:6666/ 里也是）。\n把 IP 填到弹窗的 Switch IP 框里，点「连接」。",
            "Find the IP on the Switch: System Settings → Internet → Internet Settings (also in SysDVR Settings as rtsp://IP:6666/).\nType it into the Switch IP box in the dialog and click \"Connect\".",
            "电脑上别同时开着官方 SysDVR 客户端（会占住连接）；VPN 也要关。",
            "Do not run the official SysDVR client at the same time (it holds the connection); also turn off any VPN."),
        new(GuideArtKind.Connected,
            "连上之后", "After connected",
            "看到游戏画面就成功了。\nSwitch 回到桌面、游戏暂停时画面会停住，MuMuLink 会在画面里提示你；回到游戏自动恢复，不用重连。\n声音不对？在「声音 → 使用设备声音」里切换。",
            "Once you see the game picture you are done.\nIf the Switch goes to the home menu or pauses the game, the picture stops and MuMuLink shows a hint in the video area; go back to the game and it resumes — no reconnect needed.\nNo sound? Toggle \"Sound → Use device audio\".",
            "下次连接直接点「连接 → 连接 Switch」就行，不用再看教程。",
            "Next time just choose Connect → Connect Switch; no need to read this guide again."),
    };

    private const int SwitchStepCount = 6;
    public const int ContentW = 852;
    private const int ArtW = 430, ArtH = 264, TextGap = 22;
    private const int TextW = ContentW - ArtW - TextGap;  // 400
    private const int TextX = ArtW + TextGap;             // 452

    private readonly Font _titleFont;
    private readonly StepRail _rail;
    private readonly GuideArt _art;
    private readonly Label _stepTitle, _stepBody, _fwStatus;
    private readonly TipBox _tipBox;
    private readonly Panel _fwPanel;
    private readonly Button _fwBtn, _btnPrev, _btnNext;
    private readonly int _bodyTop;
    private readonly string _nextText, _lastText;
    private readonly string? _doneText;
    private readonly string _fwBtnText, _fwDoneText, _fwAlreadyText;
    private readonly string _fwWaiting, _fwDone, _fwAlready, _fwCancel, _fwFail, _fwOldPath;

    private int _idx;
    private FirewallState _fwState = FirewallState.Unknown;
    private bool _fwMatches, _fwChecked;

    /// <summary>最后一步点主按钮（只有构造时传了完成文案才会触发）。</summary>
    public event Action? Completed;

    /// <summary>防火墙刚放行成功（宿主可借此重新搜索设备）。</summary>
    public event Action? FirewallChanged;

    public Button PrimaryButton => _btnNext;

    private static int MeasureH(string text, Font font, int width) =>
        TextRenderer.MeasureText(text, font, new Size(Math.Max(48, width), 0),
            TextFormatFlags.WordBreak | TextFormatFlags.NoPadding).Height;

    private static string T(string zh, string en) => Lang.T(zh, en);

    public SwitchGuideView(string? doneText = null)
    {
        _doneText = doneText;
        BackColor = Theme.WindowBack;
        Font = Theme.UiFont;

        _titleFont = new Font(Theme.UiFont.FontFamily, 13.5f, FontStyle.Bold);

        _rail = new StepRail { Width = ContentW, Total = Steps.Length, Location = new Point(0, 0) };
        _bodyTop = _rail.Height + 8;

        // ---- 上一步 / 下一步 ----
        string prevText = T("上一步", "Back");
        _nextText = T("下一步", "Next");
        _lastText = doneText ?? T("已经是最后一步", "That's the last step");
        int prevW = Math.Max(88, TextRenderer.MeasureText(prevText, Theme.UiFont).Width + 32);
        int nextW = Math.Max(96, new[] { _nextText, _lastText }
            .Max(s => TextRenderer.MeasureText(s, Theme.UiFont).Width) + 36);
        _btnPrev = Theme.MakeButton(prevText, prevW);
        _btnNext = Theme.MakeButton(_nextText, nextW, true);

        // ---- 防火墙放行控件（第 8 步用，其它步骤隐藏）----
        _fwBtnText = T("一键放行防火墙（弹窗点「是」）", "Allow in firewall (click Yes)");
        _fwDoneText = T("防火墙已放行 ✓", "Firewall allowed ✓");
        _fwAlreadyText = T("防火墙之前已放行 ✓", "Firewall already allowed ✓");
        _fwWaiting = T("正在等待你确认管理员权限…", "Waiting for administrator confirmation…");
        _fwDone = T("已放行：自动搜索不会再被 Windows 拦了", "Allowed: auto-discovery is no longer blocked");
        _fwAlready = T("之前已经放行过了，不用再点", "Already allowed before — nothing to do");
        _fwCancel = T("你点了「否」：要放行需要点「是」", "You clicked No — click Yes to allow it");
        _fwFail = T("放行失败：", "Failed: ");
        _fwOldPath = T("规则指向旧的程序位置，重新点一下按钮更新", "The rule points to an old path — click the button to update it");
        int fwStatusH = MeasureH(_fwCancel, Theme.UiFont, TextW) + 4;
        int fwBtnW = Math.Min(TextW, new[] { _fwBtnText, _fwDoneText, _fwAlreadyText }
            .Max(s => TextRenderer.MeasureText(s, Theme.UiFont).Width) + 40);
        _fwBtn = Theme.MakeButton(_fwBtnText, fwBtnW, true);
        _fwStatus = new Label
        {
            Text = "",
            Font = Theme.UiFont,
            ForeColor = Theme.TextDim,
            BackColor = Color.Transparent,
            AutoSize = false,
            UseMnemonic = false,
            Size = new Size(TextW, fwStatusH),
        };
        _fwStatus.Location = new Point(0, _fwBtn.Height + 8);
        _fwPanel = new Panel
        {
            BackColor = Color.Transparent,
            Visible = false,
            Size = new Size(TextW, _fwBtn.Height + 8 + fwStatusH),
        };
        _fwPanel.Controls.Add(_fwBtn);
        _fwPanel.Controls.Add(_fwStatus);

        // ---- 文字列 ----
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

        // 正文区高度取 10 步里最高的那一步（切换步骤时图、按钮都不跳动）
        int maxTextH = 0;
        foreach (var s in Steps)
        {
            int h = MeasureH(T(s.TitleZh, s.TitleEn), _titleFont, TextW) + 4 + 8;
            h += MeasureH(T(s.BodyZh, s.BodyEn), Theme.UiFont, TextW) + 4 + 12;
            string tip = T(s.TipZh, s.TipEn);
            if (tip.Length > 0) h += TipBox.CalcHeight(tip, TextW) + 12;
            if (s.FirewallAction) h += _fwPanel.Height + 12;
            maxTextH = Math.Max(maxTextH, h);
        }
        int bodyH = Math.Max(ArtH, maxTextH);
        int navY = _bodyTop + bodyH + 10;

        _art.Location = new Point(0, _bodyTop);
        _btnNext.Location = new Point(ContentW - nextW, navY);
        _btnPrev.Location = new Point(_btnNext.Left - 10 - prevW, navY);

        Controls.AddRange(new Control[] { _rail, _art, _stepTitle, _stepBody, _tipBox, _fwPanel, _btnPrev, _btnNext });
        Size = new Size(ContentW, navY + _btnNext.Height);

        _btnPrev.Click += (_, _) => Prev();
        _btnNext.Click += (_, _) => Next();
        _fwBtn.Click += (_, _) => AllowFirewallAsync();

        Go(0);
    }

    public void Prev()
    {
        if (_idx > 0) Go(_idx - 1);
    }

    public void Next()
    {
        if (_idx >= Steps.Length - 1)
        {
            if (_doneText != null) Completed?.Invoke();
            return;
        }
        Go(_idx + 1);
    }

    private void Go(int n)
    {
        _idx = Math.Clamp(n, 0, Steps.Length - 1);
        _rail.Index = _idx;
        _rail.Invalidate();
        ApplyStep(_idx);
        bool last = _idx == Steps.Length - 1;
        _btnPrev.Visible = _idx > 0;
        _btnNext.Text = last ? _lastText : _nextText;
        _btnNext.Enabled = !last || _doneText != null;
    }

    private void ApplyStep(int i)
    {
        var s = Steps[i];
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

        _fwPanel.Visible = s.FirewallAction;
        if (s.FirewallAction) _fwPanel.Location = new Point(TextX, yy);
    }

    // ---------------- 防火墙放行 ----------------

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        if (_fwChecked) return;
        _fwChecked = true;
        CheckFirewallAsync();
    }

    private void Post(Action a)
    {
        try
        {
            if (IsDisposed || !IsHandleCreated) return;
            if (InvokeRequired) BeginInvoke(a);
            else a();
        }
        catch { /* 窗口正在关闭，忽略 */ }
    }

    private void ApplyFirewallUi()
    {
        if (IsDisposed) return;
        bool allowed = _fwState == FirewallState.Allowed && _fwMatches;
        if (allowed)
        {
            _fwBtn.Text = _fwAlreadyText;
            _fwBtn.Enabled = false;
            _fwStatus.Text = _fwAlready;
            _fwStatus.ForeColor = Theme.Value;
            return;
        }
        _fwBtn.Text = _fwBtnText;
        _fwBtn.Enabled = true;
        if (_fwState == FirewallState.Allowed)
        {
            _fwStatus.Text = _fwOldPath;
            _fwStatus.ForeColor = Theme.Warn;
        }
        else
        {
            _fwStatus.Text = "";
        }
    }

    private async void CheckFirewallAsync()
    {
        var (st, match) = await Task.Run(() =>
        {
            var s = SwitchFirewall.Check(out bool m);
            return (s, m);
        });
        Post(() =>
        {
            _fwState = st;
            _fwMatches = match;
            ApplyFirewallUi();
        });
    }

    private async void AllowFirewallAsync()
    {
        _fwBtn.Enabled = false;
        _fwStatus.ForeColor = Theme.TextDim;
        _fwStatus.Text = _fwWaiting;
        var (ok, err) = await Task.Run(() =>
        {
            bool allowed = SwitchFirewall.AddRule(out string why);
            return (allowed, why);
        });
        Post(() =>
        {
            if (IsDisposed) return;
            if (ok)
            {
                _fwState = FirewallState.Allowed;
                _fwMatches = true;
                _fwBtn.Text = _fwDoneText;
                _fwBtn.Enabled = false;
                _fwStatus.Text = _fwDone;
                _fwStatus.ForeColor = Theme.Value;
                FirewallChanged?.Invoke();
            }
            else if (err == "cancel")
            {
                _fwBtn.Enabled = true;
                _fwStatus.Text = _fwCancel;
                _fwStatus.ForeColor = Theme.Warn;
            }
            else
            {
                _fwBtn.Enabled = true;
                _fwStatus.Text = _fwFail + err;
                _fwStatus.ForeColor = Theme.Bad;
            }
        });
    }

    // ---------------- 子控件 ----------------

    /// <summary>步骤进度条：左边「Switch 端 / 电脑端」标签 + 10 个圆点 + 右边「第 n / 10 步」。</summary>
    private sealed class StepRail : Control
    {
        private static readonly Font Small = new("Microsoft YaHei UI", 7.5f, FontStyle.Bold);
        private static readonly Font F8B = new("Microsoft YaHei UI", 8f, FontStyle.Bold);

        public int Index;
        public int Total = 11;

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

            bool swSide = Index < SwitchStepCount;
            string side = swSide ? Lang.T("Switch 端", "On the Switch") : Lang.T("电脑端", "On the PC");
            int pw = TextRenderer.MeasureText(side, Small).Width + 22;
            var pill = new Rectangle(0, (Height - 24) / 2, pw, 24);
            using (var p = Theme.RoundedPath(pill, 12))
            using (var b = new SolidBrush(swSide ? Color.FromArgb(58, 44, 44) : Color.FromArgb(34, 50, 74)))
                g.FillPath(b, p);
            TextRenderer.DrawText(g, side, Small, pill, swSide ? Color.FromArgb(255, 172, 172) : Theme.Accent,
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
                x += d + (i == SwitchStepCount - 1 ? gap + 10 : gap);
            }

            string stepTxt = Lang.F("第 {0} / {1} 步", "Step {0} of {1}", Index + 1, Total);
            TextRenderer.DrawText(g, stepTxt, F8B, new Rectangle(Width - 200, 0, 200, Height), Theme.Text,
                TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>小提示框：圆角深色底 + 左侧蓝条 + 自动换行的提示文字（如「注意」「小窍门」）。</summary>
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
            return MeasureH(text, Theme.UiFont, w) + PadY * 2;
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
