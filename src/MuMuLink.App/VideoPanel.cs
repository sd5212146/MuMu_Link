using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace MuMuLink.App;

/// <summary>
/// 承载 D3D11 交换链的面板：不擦除背景、不参与 WinForms 双缓冲，画面完全由 GPU 呈现。
/// 未连接时在这里画占位提示；正在连接/等待时画旋转圈 + 步骤清单 + 已等待秒数，
/// 让用户一眼看出“程序在干活”，而不是和掉线一样一动不动。
/// </summary>
public sealed class VideoPanel : Panel
{
    private static readonly System.Drawing.Font HintTitleFont = new("Microsoft YaHei UI", 15f, FontStyle.Bold);
    private static readonly System.Drawing.Font HintBodyFont = new("Microsoft YaHei UI", 10.5f);
    private static readonly System.Drawing.Font HintButtonFont = new("Microsoft YaHei UI", 10f);
    private static readonly System.Drawing.Font BusyTitleFont = new("Microsoft YaHei UI", 14f, FontStyle.Bold);
    private static readonly System.Drawing.Font BusyStepFont = new("Microsoft YaHei UI", 11f);
    private static readonly System.Drawing.Font BusyListFont = new("Microsoft YaHei UI", 10f);
    private static readonly System.Drawing.Font BusySmallFont = new("Microsoft YaHei UI", 9.5f);

    private readonly System.Windows.Forms.Timer _busyTimer = new() { Interval = 40 };
    private readonly Stopwatch _busySw = new();
    private string[] _busySteps = Array.Empty<string>();
    private int _busyStepIndex = -1;
    // 进度条：_busyTarget<0 表示不确定进度（来回滑），否则 0..1 平滑追过去
    private double _busyTarget = -1;
    private double _busyShown;
    private bool _busyAuto;
    private Bitmap? _buf;
    // 视频单独画在这个子窗口上：断开时隐藏它，父面板的 GDI 初始页就能干净露出来，
    // 不再受 D3D 交换链被 DWM 缓存最后一帧影响；子窗口对鼠标命中透明，事件仍归本面板。
    private readonly SurfaceControl _surface = new() { Dock = DockStyle.Fill, BackColor = System.Drawing.Color.Black };
    // 未连接引导页上按钮的位置（绘制时填、鼠标命中测试时用）与悬停项
    private readonly List<(Rectangle Rect, int Index)> _hintRects = new();
    private int _hintHover = -1;

    /// <summary>未连接时在画面区显示的提示。断开后不能只留一张黑屏，得告诉用户下一步点哪。</summary>
    public bool ShowHint { get; set; }
    public string HintTitle { get; set; } = "";
    public string HintLines { get; set; } = "";

    /// <summary>未连接引导页上的直达按钮（点一下直接开始连接），没连上时在画面中间显示。</summary>
    public HintButton[] HintButtons
    {
        get => _hintButtons;
        set
        {
            _hintButtons = value ?? Array.Empty<HintButton>();
            ResetHintHover();
        }
    }
    private HintButton[] _hintButtons = Array.Empty<HintButton>();

    /// <summary>引导页按钮：文本 + 点击回调，Primary 为主按钮（蓝色实心）。</summary>
    public sealed record HintButton(string Text, Action OnClick, bool Primary = false);

    private void ResetHintHover()
    {
        _hintHover = -1;
        _hintRects.Clear();
        if (Cursor != Cursors.Default) Cursor = Cursors.Default;
    }

    /// <summary>正在连接/等待时的动态提示（优先于静态占位提示显示）。</summary>
    public bool Busy { get; private set; }
    public string BusyTitle { get; private set; } = "";
    public string BusyStep { get; private set; } = "";
    public string BusyNote { get; private set; } = "";

    public VideoPanel()
    {
        // 不用 WinForms 自带双缓冲：提示层自己先画到离屏位图再一次性贴上去（单次 blit，不闪）；
        // 已连上时不擦背景，避免在 GPU 画面上闪一下黑。
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.Opaque | ControlStyles.ResizeRedraw, true);
        DoubleBuffered = false;
        BackColor = System.Drawing.Color.Black;
        TabStop = true;
        // 关掉输入法：画面区只收原始键码（否则开着中文输入法时按 J 会被拦成 ProcessKey，键盘当手柄/键盘传掌机都失效）
        ImeMode = ImeMode.Disable;
        Controls.Add(_surface);
        _surface.Visible = false;
        _busyTimer.Tick += (_, _) =>
        {
            if (!Busy) { _busyTimer.Stop(); return; }
            if (_busyTarget >= 0) _busyShown += (_busyTarget - _busyShown) * 0.18;
            Invalidate();
        };
    }

    // ---------------- 连接等待状态 ----------------

    /// <summary>进入“正在处理”状态：旋转圈 + 标题 + 当前步骤 + 进度条 + 可选步骤清单/备注 + 已等待秒数。</summary>
    /// <param name="progress">0..1 确定进度；不传则根据步骤清单自动推，没步骤清单就显示不确定进度条。</param>
    public void SetBusy(string title, string step, string note = "", string[]? steps = null, int stepIndex = -1,
                        double progress = -1)
    {
        if (!Busy)
        {
            Busy = true;
            _busySw.Restart();
            _busyTimer.Start();
            _busyShown = 0;
        }
        BusyTitle = title ?? "";
        BusyStep = step ?? "";
        BusyNote = note ?? "";
        _busySteps = steps ?? Array.Empty<string>();
        _busyStepIndex = stepIndex;
        if (progress >= 0) { _busyTarget = Math.Clamp(progress, 0, 1); _busyAuto = false; }
        else { _busyAuto = true; _busyTarget = AutoTarget(); }
        ShowHint = false;
        ResetHintHover();
        // 等待期间视频子窗口必须收起来：它是黑色不透明子窗口，留着会把提示文字盖掉一块
        if (_surface.Visible) _surface.Visible = false;
        Invalidate();
    }

    /// <summary>只更新当前步骤（不重置已等待时间）。</summary>
    public void UpdateBusy(string? step = null, int? stepIndex = null, string? note = null,
                           string? title = null, string[]? steps = null, double? progress = null)
    {
        if (!Busy) return;
        if (step != null) BusyStep = step;
        if (stepIndex.HasValue) _busyStepIndex = stepIndex.Value;
        if (note != null) BusyNote = note;
        if (title != null) BusyTitle = title;
        if (steps != null) _busySteps = steps;
        if (progress.HasValue) { _busyTarget = Math.Clamp(progress.Value, 0, 1); _busyAuto = false; }
        else if (_busyAuto) _busyTarget = AutoTarget();
        Invalidate();
    }

    private double AutoTarget() =>
        _busySteps.Length > 0 && _busyStepIndex >= 0
            ? (_busyStepIndex + 0.5) / _busySteps.Length
            : -1;

    public void ClearBusy()
    {
        if (!Busy) return;
        Busy = false;
        _busyTimer.Stop();
        _busySw.Stop();
        Invalidate();
    }

    /// <summary>
    /// 连接成功交给 D3D 接管画面：只清掉“正在连接”状态，不 Invalidate、不擦背景。
    /// 屏幕上的最后一帧提示会一直留着，直到 GPU 第一帧直接盖上去，中间不会闪黑。
    /// </summary>
    public void ClearBusyForVideo()
    {
        if (Busy)
        {
            Busy = false;
            _busyTimer.Stop();
            _busySw.Stop();
        }
        ShowHint = false;
        ResetHintHover();
    }

    /// <summary>
    /// 已连接时的临时提示（如 Switch 回桌面没画面）撤掉时不擦屏：
    /// 等下一帧 GPU 画面直接盖上来，避免闪一下黑。
    /// </summary>
    public void ClearHintKeepFrame()
    {
        if (!ShowHint && _hintButtons.Length == 0) return;
        ShowHint = false;
        HintTitle = "";
        HintLines = "";
        _hintButtons = Array.Empty<HintButton>();
        ResetHintHover();
    }

    /// <summary>D3D 交换链真正绑定的子窗口句柄：视频画在这里，断开时隐藏子窗口即可让父面板 GDI 初始页露出。</summary>
    public IntPtr RenderHandle => _surface.Handle;

    /// <summary>连接成功、交给 GPU 时调用：显示视频子窗口。</summary>
    public void ShowSurface()
    {
        if (!_surface.Visible) _surface.Visible = true;
        _surface.BringToFront();
    }

    /// <summary>断开/显示提示时调用：隐藏视频子窗口，父面板的 GDI 初始页就能画出来。</summary>
    public void HideSurface()
    {
        if (_surface.Visible) _surface.Visible = false;
        Invalidate();
    }

    /// <summary>只承载 D3D 交换链的子窗口：不参与焦点，且对鼠标命中透明，事件仍落到父面板（触摸/双击全屏照常）。</summary>
    private sealed class SurfaceControl : Control
    {
        public SurfaceControl()
        {
            SetStyle(ControlStyles.Selectable, false);
            TabStop = false;
        }
        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x0084;
            if (m.Msg == WM_NCHITTEST) { m.Result = (IntPtr)(-1); return; }   // HTTRANSPARENT：鼠标交给父窗口
            base.WndProc(ref m);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _busyTimer.Stop();
            _busyTimer.Dispose();
            _buf?.Dispose();
            _buf = null;
        }
        base.Dispose(disposing);
    }

    private void EnsureBuffer()
    {
        int w = Math.Max(1, ClientSize.Width), h = Math.Max(1, ClientSize.Height);
        if (_buf == null || _buf.Width != w || _buf.Height != h)
        {
            _buf?.Dispose();
            _buf = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // 既不在等待也没提示（已连上，画面由 GPU 呈现）：什么都不画，避免把 GPU 画面擦黑
        if (!Busy && (!ShowHint || HintTitle.Length == 0)) return;

        // 先离屏画完再一次性贴上去：不会出现“先黑一下再出字”的闪烁
        EnsureBuffer();
        using (var g = Graphics.FromImage(_buf!))
        {
            g.Clear(BackColor);
            if (Busy) DrawBusy(g);
            else DrawHint(g);
        }
        e.Graphics.DrawImageUnscaled(_buf!, 0, 0);
    }

    /// <summary>
    /// 未连接引导页：深色渐变底 + 居中圆角卡片（图标、标题、说明、直达连接按钮）。
    /// 所有高度都用 TextRenderer.MeasureText 实测，卡片随内容伸缩，高 DPI 下不截字不重叠。
    /// </summary>
    private void DrawHint(Graphics g)
    {
        _hintRects.Clear();
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;

        using (var bg = new LinearGradientBrush(new Rectangle(0, 0, w, h),
                   System.Drawing.Color.FromArgb(15, 18, 24), System.Drawing.Color.FromArgb(3, 4, 6),
                   LinearGradientMode.Vertical))
            g.FillRectangle(bg, 0, 0, w, h);

        var buttons = _hintButtons;
        bool hasBody = HintLines.Length > 0;
        int cardW = Math.Min(Math.Max(280, w - 48), 580);
        const int padX = 36, padY = 30;
        int innerW = cardW - padX * 2;
        const TextFormatFlags wrapCenter = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;

        Size titleSize = TextRenderer.MeasureText(g, HintTitle, HintTitleFont, new Size(innerW, 0), wrapCenter);
        Size bodySize = hasBody ? TextRenderer.MeasureText(g, HintLines, HintBodyFont, new Size(innerW, 0), wrapCenter) : Size.Empty;

        const int iconD = 48, gapIcon = 16, gapTitle = 8, gapBody = 24, btnGap = 10;
        int btnH = Math.Max(42, TextRenderer.MeasureText(g, "连接", HintButtonFont).Height + 20);

        // 按钮一行放得下就横排；窄窗口或英文长标签放不下就竖排，绝不挤出卡片
        int[] btnW = new int[buttons.Length];
        int rowW = 0;
        for (int i = 0; i < buttons.Length; i++)
        {
            btnW[i] = TextRenderer.MeasureText(g, buttons[i].Text, HintButtonFont).Width + 44;
            rowW += btnW[i] + (i > 0 ? btnGap : 0);
        }
        bool stack = buttons.Length > 0 && rowW > innerW;
        if (stack)
        {
            int maxW = 0;
            foreach (var b in buttons) maxW = Math.Max(maxW, Math.Min(innerW, Math.Max(TextRenderer.MeasureText(g, b.Text, HintButtonFont).Width + 44, 150)));
            for (int i = 0; i < buttons.Length; i++) btnW[i] = maxW;
        }
        int btnBlockH = buttons.Length == 0 ? 0 : stack ? buttons.Length * btnH + (buttons.Length - 1) * btnGap : btnH;

        int contentH = iconD + gapIcon + titleSize.Height + (hasBody ? gapTitle + bodySize.Height : 0)
                       + (buttons.Length > 0 ? gapBody + btnBlockH : 0);
        int cardH = contentH + padY * 2;
        int cardX = Math.Max(0, (w - cardW) / 2);
        int cardY = Math.Max(12, (h - cardH) / 2);

        var oldSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var cardPath = RoundRect(new RectangleF(cardX, cardY, cardW, cardH), 14f))
        using (var cardBrush = new SolidBrush(System.Drawing.Color.FromArgb(21, 24, 30)))
        using (var cardPen = new Pen(System.Drawing.Color.FromArgb(46, 53, 64), 1f))
        {
            g.FillPath(cardBrush, cardPath);
            g.DrawPath(cardPen, cardPath);
        }

        // 顶部图标：蓝底渐变圆角方块 + 白色播放三角
        int ix = cardX + (cardW - iconD) / 2;
        int iy = cardY + padY;
        using (var iconPath = RoundRect(new RectangleF(ix, iy, iconD, iconD), 13f))
        using (var iconBrush = new LinearGradientBrush(new RectangleF(ix, iy, iconD, iconD),
                   System.Drawing.Color.FromArgb(88, 170, 255), System.Drawing.Color.FromArgb(40, 110, 212),
                   LinearGradientMode.ForwardDiagonal))
            g.FillPath(iconBrush, iconPath);
        using (var tri = new GraphicsPath())
        {
            float tx = ix + iconD / 2f, ty = iy + iconD / 2f;
            tri.AddPolygon(new[]
            {
                new PointF(tx - 5.5f, ty - 8.5f), new PointF(tx + 9.5f, ty), new PointF(tx - 5.5f, ty + 8.5f)
            });
            using var triBrush = new SolidBrush(System.Drawing.Color.White);
            g.FillPath(triBrush, tri);
        }
        g.SmoothingMode = oldSmooth;

        int y = iy + iconD + gapIcon;
        TextRenderer.DrawText(g, HintTitle, HintTitleFont, new Rectangle(cardX + padX, y, innerW, titleSize.Height),
                              System.Drawing.Color.FromArgb(232, 236, 242), wrapCenter);
        y += titleSize.Height;
        if (hasBody)
        {
            y += gapTitle;
            TextRenderer.DrawText(g, HintLines, HintBodyFont, new Rectangle(cardX + padX, y, innerW, bodySize.Height),
                                  System.Drawing.Color.FromArgb(152, 160, 172), wrapCenter);
            y += bodySize.Height;
        }
        if (buttons.Length > 0)
        {
            y += gapBody;
            int bx = stack ? 0 : cardX + (cardW - rowW) / 2;
            for (int i = 0; i < buttons.Length; i++)
            {
                if (stack) bx = cardX + (cardW - btnW[i]) / 2;
                DrawHintButton(g, buttons[i], i, new Rectangle(bx, y, btnW[i], btnH));
                if (stack) y += btnH + btnGap; else bx += btnW[i] + btnGap;
            }
        }
    }

    private void DrawHintButton(Graphics g, HintButton b, int index, Rectangle r)
    {
        _hintRects.Add((r, index));
        bool hover = _hintHover == index;
        // 三个按钮统一用同一套配色（不再区分主/次），观感一致
        System.Drawing.Color fill = hover ? System.Drawing.Color.FromArgb(68, 144, 244) : Theme.AccentStrong;
        System.Drawing.Color border = hover ? System.Drawing.Color.FromArgb(142, 194, 255) : Theme.Accent;
        System.Drawing.Color text = System.Drawing.Color.White;

        var oldSmooth = g.SmoothingMode;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var path = RoundRect(new RectangleF(r.X, r.Y, r.Width, r.Height), 9f))
        using (var brush = new SolidBrush(fill))
        using (var pen = new Pen(border, 1.2f))
        {
            g.FillPath(brush, path);
            g.DrawPath(pen, path);
        }
        g.SmoothingMode = oldSmooth;

        TextRenderer.DrawText(g, b.Text, HintButtonFont, r, text,
                              TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }

    private int HitHint(Point p)
    {
        if (!ShowHint || Busy || _hintButtons.Length == 0) return -1;
        for (int i = _hintRects.Count - 1; i >= 0; i--)
            if (_hintRects[i].Rect.Contains(p)) return _hintRects[i].Index;
        return -1;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        int hit = HitHint(e.Location);
        if (hit == _hintHover) return;
        _hintHover = hit;
        Cursor = hit >= 0 ? Cursors.Hand : Cursors.Default;
        if (ShowHint && !Busy) Invalidate();
    }

    protected override void OnMouseLeave(EventArgs e)
    {
        base.OnMouseLeave(e);
        if (_hintHover == -1) return;
        _hintHover = -1;
        Cursor = Cursors.Default;
        if (ShowHint && !Busy) Invalidate();
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        // 引导页按钮自己吃掉这次点击，不当成触摸/双击传下去
        if (e.Button == MouseButtons.Left && ShowHint && !Busy)
        {
            int hit = HitHint(e.Location);
            if (hit < 0)
            {
                // 命中矩形只在 DrawHint 里生成；被模态弹窗盖住再关闭后那块区域可能没及时重绘，
                // 矩形失效导致“看得到按钮但点不动”。强制同步重绘一次再判一次。
                Invalidate();
                Update();
                hit = HitHint(e.Location);
            }
            if (hit >= 0 && hit < _hintButtons.Length)
            {
                ResetHintHover();
                _hintButtons[hit].OnClick();
                return;
            }
        }
        base.OnMouseDown(e);
    }

    private static GraphicsPath RoundRect(RectangleF r, float radius)
    {
        var path = new GraphicsPath();
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        if (d <= 0.5f) { path.AddRectangle(r); return path; }
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    private void DrawBusy(Graphics g)
    {
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        int cx = w / 2;

        bool hasSteps = _busySteps.Length > 0;
        bool hasNote = BusyNote.Length > 0;
        // 各段高度按字体实测，不写死：高 DPI 下 14pt/11pt 实际行高会超过固定值，写死会让上下两行挤叠
        const int spinBox = 40, gapSpin = 16, gapTitle = 14, barRegion = 34;
        int titleH = Math.Max(30, TextRenderer.MeasureText(g, BusyTitle, BusyTitleFont,
            new Size(Math.Max(40, w - 40), 0), TextFormatFlags.HorizontalCenter).Height);
        int stepH = Math.Max(26, TextRenderer.MeasureText(g, BusyStep, BusyStepFont).Height);
        int noteH = hasNote ? Math.Max(24, TextRenderer.MeasureText(g, BusyNote, BusySmallFont).Height) : 0;
        int listRowH = Math.Max(26, TextRenderer.MeasureText(g, "连接掌机", BusyListFont).Height + 10);
        // 最后一行「已等待 X 秒」的高度也要实测：写死 20px 在高 DPI 下会把字裁半截，看起来像被黑块挡住
        int elapsedH = Math.Max(20, TextRenderer.MeasureText(g, "已等待 888 秒", BusySmallFont).Height + 4);
        int blockH = spinBox + gapSpin + titleH + gapTitle + stepH + barRegion;
        if (hasNote) blockH += noteH;
        if (hasSteps) blockH += 18 + _busySteps.Length * listRowH;
        blockH += 16 + elapsedH;
        int y = Math.Max(8, h / 2 - blockH / 2);

        double ms = _busySw.Elapsed.TotalMilliseconds;
        var oldSmooth = g.SmoothingMode;

        // 旋转圈：底圈 + 转动的 100° 亮弧
        const int spinR = 15;
        var spinRect = new RectangleF(cx - spinR, y, spinR * 2, spinR * 2);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var backPen = new Pen(Theme.Line, 3f))
            g.DrawEllipse(backPen, spinRect);
        float angle = (float)(ms % 1100.0 / 1100.0 * 360.0);
        using (var arcPen = new Pen(Theme.Accent, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            g.DrawArc(arcPen, spinRect, angle, 100f);
        g.SmoothingMode = oldSmooth;
        y += spinBox + gapSpin;

        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(g, BusyTitle, BusyTitleFont, new Rectangle(0, y, w, titleH), Theme.Text, center);
        y += titleH + gapTitle;

        // 当前步骤：文字后面的点按节奏变化，让人知道没有卡死
        int dots = 1 + (int)(ms / 340.0 % 3);
        string stepBase = BusyStep.TrimEnd('…', '.', ' ');
        TextRenderer.DrawText(g, stepBase + new string('.', dots), BusyStepFont,
                              new Rectangle(20, y, Math.Max(40, w - 40), stepH), Theme.Accent, center);
        y += stepH;

        // 进度条：确定进度就按百分比平滑推进 + 流光；不确定（没步骤信息）就来回滑
        const int barH = 8;
        bool determinate = _busyTarget >= 0;
        int pctW = determinate ? 44 : 0;
        int barW = Math.Min(320, Math.Max(120, w - 160 - pctW));
        int totalW = barW + pctW;
        int bx = Math.Max(16, cx - totalW / 2);
        int by = y + 18;
        var trackRect = new RectangleF(bx, by, barW, barH);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var trackPath = RoundRect(trackRect, barH / 2f))
        using (var trackBrush = new SolidBrush(Theme.ControlBack))
            g.FillPath(trackBrush, trackPath);
        using (var trackClip = RoundRect(trackRect, barH / 2f))
        {
            var oldClip = g.Clip;
            g.SetClip(trackClip, CombineMode.Intersect);
            if (determinate)
            {
                float frac = (float)Math.Clamp(_busyShown, 0.0, 1.0);
                float fillW = barW * frac;
                if (fillW >= 2f)
                {
                    var fillRect = new RectangleF(bx, by, Math.Max(barH, fillW), barH);
                    using var fillPath = RoundRect(fillRect, barH / 2f);
                    using var fillBrush = new LinearGradientBrush(
                        new RectangleF(bx, by, Math.Max(1f, barW), barH),
                        Theme.AccentStrong, Theme.Accent, LinearGradientMode.Horizontal);
                    g.FillPath(fillBrush, fillPath);
                    // 流光：一道柔和的亮带从左到右扫过已填充部分，表明没卡死
                    float sx = bx + (float)((ms / 1300.0) % 1.0) * (barW + 90) - 90;
                    var shineRect = new RectangleF(sx, by, 60, barH);
                    using var shine = new LinearGradientBrush(shineRect,
                        System.Drawing.Color.FromArgb(0, 255, 255, 255),
                        System.Drawing.Color.FromArgb(0, 255, 255, 255), LinearGradientMode.Horizontal);
                    var blend = new ColorBlend(3)
                    {
                        Colors = new[]
                        {
                            System.Drawing.Color.FromArgb(0, 255, 255, 255),
                            System.Drawing.Color.FromArgb(110, 255, 255, 255),
                            System.Drawing.Color.FromArgb(0, 255, 255, 255),
                        },
                        Positions = new[] { 0f, 0.5f, 1f }
                    };
                    shine.InterpolationColors = blend;
                    g.FillRectangle(shine, shineRect);
                }
            }
            else
            {
                float segW = barW * 0.32f;
                float sx = bx + (float)((ms / 1100.0) % 1.0) * (barW + segW) - segW;
                using var segPath = RoundRect(new RectangleF(sx, by, segW, barH), barH / 2f);
                using var segBrush = new SolidBrush(Theme.Accent);
                g.FillPath(segBrush, segPath);
            }
            g.Clip = oldClip;
        }
        if (determinate)
        {
            int pct = (int)Math.Round(Math.Clamp(_busyShown, 0.0, 1.0) * 100);
            int pctH = Math.Max(18, TextRenderer.MeasureText(g, pct + "%", BusySmallFont).Height);
            TextRenderer.DrawText(g, pct + "%", BusySmallFont,
                                  new Rectangle(bx + barW + 8, by + barH / 2 - pctH / 2, pctW, pctH), Theme.TextDim,
                                  TextFormatFlags.Left);
        }
        g.SmoothingMode = oldSmooth;
        y += barRegion;

        if (hasNote)
        {
            TextRenderer.DrawText(g, BusyNote, BusySmallFont,
                                  new Rectangle(24, y, Math.Max(40, w - 48), noteH), Theme.TextDim,
                                  center | TextFormatFlags.EndEllipsis);
            y += noteH;
        }

        if (hasSteps)
        {
            y += 18;
            int listW = 0;
            foreach (var s in _busySteps) listW = Math.Max(listW, 24 + TextRenderer.MeasureText(s, BusyListFont).Width);
            int x = Math.Max(8, cx - listW / 2);
            for (int i = 0; i < _busySteps.Length; i++)
            {
                int rowCy = y + listRowH / 2;
                bool done = _busyStepIndex >= 0 && i < _busyStepIndex;
                bool active = i == _busyStepIndex;
                System.Drawing.Color color;
                if (done)
                {
                    color = Theme.Value;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using var ck = new Pen(Theme.Value, 2f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                    g.DrawLines(ck, new[]
                    {
                        new PointF(x + 2, rowCy), new PointF(x + 6.5f, rowCy + 4.5f), new PointF(x + 14, rowCy - 4.5f)
                    });
                    g.SmoothingMode = oldSmooth;
                }
                else if (active)
                {
                    color = Theme.Text;
                    float pulse = 0.5f + 0.5f * MathF.Sin((float)(ms / 1000.0 * Math.PI * 2 * 1.1));
                    float r = 4.2f + 1.6f * pulse;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using var br = new SolidBrush(Theme.Accent);
                    g.FillEllipse(br, x + 8 - r, rowCy - r, r * 2, r * 2);
                    g.SmoothingMode = oldSmooth;
                }
                else
                {
                    color = Theme.TextDim;
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    using var pen = new Pen(Theme.Line, 1.6f);
                    g.DrawEllipse(pen, x + 4, rowCy - 4, 8, 8);
                    g.SmoothingMode = oldSmooth;
                }
                TextRenderer.DrawText(g, _busySteps[i], BusyListFont,
                                      new Rectangle(x + 24, y, Math.Max(40, w - x - 24 - 8), listRowH),
                                      color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y += listRowH;
            }
        }

        y += 16;
        int sec = (int)_busySw.Elapsed.TotalSeconds;
        TextRenderer.DrawText(g, Lang.F("已等待 {0} 秒", "Elapsed {0}s", sec), BusySmallFont,
                              new Rectangle(0, y, w, elapsedH), Theme.TextDim, center);
    }

    /// <summary>让面板始终能收到键盘事件（含子控件聚焦时）。</summary>
    protected override bool IsInputKey(Keys keyData) => true;
}

internal static class Win32
{
    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

    [DllImport("user32.dll")]
    public static extern bool GetCursorPos(out POINT lpPoint);

    [StructLayout(LayoutKind.Sequential)]
    public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT { public int X, Y; }
}
