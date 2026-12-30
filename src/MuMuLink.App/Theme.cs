using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Text;

namespace MuMuLink.App;

/// <summary>
/// 统一深色主题。集中管理配色与控件样式，避免各处硬编码导致风格不一致。
/// </summary>
internal static class Theme
{
    public static readonly Color WindowBack = Color.FromArgb(24, 26, 30);
    public static readonly Color BarBack = Color.FromArgb(32, 35, 41);
    public static readonly Color PanelBack = Color.FromArgb(30, 33, 38);
    public static readonly Color SectionBack = Color.FromArgb(40, 44, 51);
    public static readonly Color ControlBack = Color.FromArgb(48, 53, 61);
    public static readonly Color ControlHover = Color.FromArgb(60, 66, 76);
    // 输入框/下拉框底色比按钮更深一档，边框用明显的亮灰蓝，一眼区分“填的”和“点的”
    public static readonly Color FieldBack = Color.FromArgb(35, 39, 46);
    public static readonly Color ButtonBorder = Color.FromArgb(86, 94, 108);
    public static readonly Color Accent = Color.FromArgb(74, 156, 255);
    public static readonly Color AccentStrong = Color.FromArgb(46, 124, 224);
    public static readonly Color Text = Color.FromArgb(223, 227, 232);
    public static readonly Color TextDim = Color.FromArgb(150, 158, 170);
    public static readonly Color Value = Color.FromArgb(126, 222, 176);
    public static readonly Color Warn = Color.FromArgb(240, 178, 107);
    public static readonly Color Bad = Color.FromArgb(232, 122, 122);
    public static readonly Color Line = Color.FromArgb(52, 57, 65);

    public static readonly Font UiFont = new("Microsoft YaHei UI", 9f);
    public static readonly Font UiBold = new("Microsoft YaHei UI", 9f, FontStyle.Bold);
    public static readonly Font Mono = new("Consolas", 9.5f);

    [DllImport("user32.dll")]
    private static extern bool SetLayeredWindowAttributes(IntPtr hwnd, uint crKey, byte bAlpha, uint dwFlags);
    [DllImport("user32.dll")]
    private static extern bool ValidateRect(IntPtr hWnd, IntPtr lpRect);

    internal static void MakeLayered(Control c, byte alpha)
    {
        // 给子控件加整体透明度（Win8+ 支持分层子窗口）。
        // 普通 WinForms 子控件的“半透明”只是拿父窗口背景重画，压不到 D3D 画面上，必须靠分层窗口。
        try { SetLayeredWindowAttributes(c.Handle, 0, alpha, 0x2); }
        catch { /* 老系统不支持就退回普通面板 */ }
    }
    // HUD 专用字体（静态缓存，避免每次重绘 new Font 泄漏 GDI 句柄）
    internal static readonly Font HudLabelFont = new("Microsoft YaHei UI", 7.5f);
    internal static readonly Font HudValueFont = new("Microsoft YaHei UI", 15f, FontStyle.Bold);
    internal static readonly Font HudUnitFont = new("Microsoft YaHei UI", 8f);
    internal static readonly Font HudSmallFont = new("Microsoft YaHei UI", 8f);

    public static void Apply(Form f)
    {
        f.BackColor = WindowBack;
        f.ForeColor = Text;
        f.Font = UiFont;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    private static extern int SetWindowTheme(IntPtr hwnd, string? subAppName, string? subIdList);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

    private delegate bool EnumChildProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumChildProc lpEnumFunc, IntPtr lParam);

    /// <summary>
    /// 把滚动容器（AutoScroll 的面板/列表）的原生滚动条切成深色。
    /// WinForms 没有滚动条配色属性，这里靠 uxtheme 的 "DarkMode_Explorer" 主题实现；
    /// 滚动条窗口是懒创建的，所以挂到布局/尺寸/滚轮事件上反复套一下（重复调用无副作用）。
    /// </summary>
    public static void EnableDarkScrollbars(Control host)
    {
        void Apply()
        {
            if (!host.IsHandleCreated) return;
            try { SetWindowTheme(host.Handle, "DarkMode_Explorer", null); } catch { }
            try
            {
                EnumChildWindows(host.Handle, (h, _) =>
                {
                    var sb = new StringBuilder(64);
                    if (GetClassName(h, sb, sb.Capacity) > 0 &&
                        sb.ToString().StartsWith("ScrollBar", StringComparison.Ordinal))
                    {
                        try { SetWindowTheme(h, "DarkMode_Explorer", null); } catch { }
                    }
                    return true;
                }, IntPtr.Zero);
            }
            catch { }
        }

        host.HandleCreated += (_, _) => Apply();
        host.Layout += (_, _) => Apply();
        host.Resize += (_, _) => Apply();
        host.MouseWheel += (_, _) => Apply();
        host.VisibleChanged += (_, _) => { if (host.Visible) Apply(); };
        if (host.IsHandleCreated) Apply();
    }

    /// <summary>把系统标题栏也切成深色，不然白标题栏跟深色界面很突兜。</summary>
    public static void DarkTitleBar(Form f)
    {
        try
        {
            int on = 1;
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE（Win10 1903+）；19 是早期版本
            if (DwmSetWindowAttribute(f.Handle, 20, ref on, sizeof(int)) != 0)
                DwmSetWindowAttribute(f.Handle, 19, ref on, sizeof(int));
        }
        catch { /* 老系统没有这个属性，忽略 */ }
    }

    /// <summary>控件实际所处的背景色：跳过 Transparent 的容器一路向上找，用于自绘控件抠圆角。</summary>
    internal static Color ParentBack(Control c)
    {
        for (Control? p = c.Parent; p != null; p = p.Parent)
            if (p.BackColor != Color.Transparent && p.BackColor.A == 255) return p.BackColor;
        return WindowBack;
    }

    public static Button MakeButton(string text, int w, bool primary = false)
    {
        var b = new RoundedButton
        {
            Text = text,
            Size = new Size(w, 26),
            BackColor = primary ? AccentStrong : ControlBack,
            ForeColor = primary ? Color.White : Text,
            Font = UiFont,
            Margin = new Padding(5, 0, 0, 0),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        b.FlatAppearance.BorderColor = primary ? Accent : ButtonBorder;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = primary ? Accent : ControlHover;
        b.FlatAppearance.MouseDownBackColor = primary ? AccentStrong : SectionBack;
        return b;
    }

    public static ComboBox MakeCombo(int w)
    {
        var c = new DarkComboBox
        {
            Size = new Size(w, 26),
            Margin = new Padding(5, 0, 0, 0),
        };
        return c;
    }

    /// <summary>
    /// 自绘深色下拉框：和按钮同一套圆角与描边，但底色更深（FieldBack，像输入框），
    /// 右侧自绘分隔线 + 小箭头；下拉列表也自绘（深底、选中项主题蓝），
    /// 不用系统 FlatStyle.Flat 那个白底箭头钮和白边列表，避免跟深色界面踢脚。
    /// </summary>
    internal sealed class DarkComboBox : ComboBox
    {
        private const int WM_PAINT = 0x000F, WM_ERASEBKGND = 0x0014;
        private bool _focus, _hover;

        public DarkComboBox()
        {
            DropDownStyle = ComboBoxStyle.DropDownList;
            FlatStyle = FlatStyle.Flat;
            BackColor = FieldBack;
            ForeColor = Theme.Text;
            Font = UiFont;
            DrawMode = DrawMode.OwnerDrawFixed;
            // 20 + 边框 6 = 控件高 26，和按钮同高，且比行高 32 左右各留 3px 空隙
            ItemHeight = 20;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            // 下拉列表至少按最长选项撑宽，免得中文选项被截成「...」
            DropDown += (_, _) =>
            {
                int w = Width;
                foreach (object it in Items)
                {
                    int need = TextRenderer.MeasureText(GetItemText(it), Font, new Size(int.MaxValue, int.MaxValue),
                        TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix).Width + 30;
                    if (need > w) w = need;
                }
                int max = Math.Max(120, Screen.FromControl(this).WorkingArea.Width - 40);
                DropDownWidth = Math.Min(w, max);
            };
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_ERASEBKGND) { m.Result = (IntPtr)1; return; }
            if (m.Msg == WM_PAINT)
            {
                using var g = Graphics.FromHwnd(Handle);
                var r = new Rectangle(0, 0, Width - 1, Height - 1);
                // 先铺父容器底色把四角抠出来，再画圆角框（和按钮同一圆角半径）
                g.Clear(ParentBack(this));
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (var path = RoundedPath(r, 5))
                using (var bg = new SolidBrush(Enabled ? FieldBack : PanelBack))
                using (var edge = new Pen(_focus ? Accent : _hover ? ButtonBorder : Line))
                {
                    g.FillPath(bg, path);
                    g.DrawPath(edge, path);
                }
                if (SelectedIndex >= 0)
                {
                    string t = GetItemText(Items[SelectedIndex]);
                    TextRenderer.DrawText(g, t, Font, new Rectangle(9, 0, Width - 36, Height), Enabled ? ForeColor : TextDim,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
                }
                // 右侧箭头区的细分隔线 + 向下小箭头（自绘，不依赖系统主题）
                using (var sep = new Pen(Color.FromArgb(120, Line.R, Line.G, Line.B)))
                    g.DrawLine(sep, Width - 27, 6, Width - 27, Height - 7);
                using (var arrow = new Pen(Enabled ? TextDim : Line, 1.6f))
                {
                    int cx = Width - 17, cy = Height / 2;
                    g.DrawLines(arrow, new[]
                    {
                        new Point(cx - 4, cy - 2), new Point(cx, cy + 2), new Point(cx + 4, cy - 2),
                    });
                }
                ValidateRect(Handle, IntPtr.Zero);
                return;
            }
            base.WndProc(ref m);
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            if (e.Index < 0) return;
            bool sel = (e.State & DrawItemState.Selected) != 0;
            using (var bg = new SolidBrush(sel ? AccentStrong : FieldBack))
                e.Graphics.FillRectangle(bg, e.Bounds);
            string t = GetItemText(Items[e.Index]);
            TextRenderer.DrawText(e.Graphics, t, Font,
                new Rectangle(e.Bounds.X + 9, e.Bounds.Y, e.Bounds.Width - 12, e.Bounds.Height), sel ? Color.White : Theme.Text,
                TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { _focus = true; Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { _focus = false; Invalidate(); base.OnLostFocus(e); }
        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Invalidate(); }
    }

    public static CheckBox MakeCheck(string text)
    {
        return new CheckBox
        {
            Text = text,
            AutoSize = true,
            ForeColor = Text,
            BackColor = Color.Transparent,
            Font = UiFont,
            Margin = new Padding(6, 8, 0, 0),
        };
    }

    public static Label MakeLabel(string text, bool dim = true)
    {
        return new Label
        {
            Text = text,
            AutoSize = true,
            ForeColor = dim ? TextDim : Text,
            BackColor = Color.Transparent,
            Font = UiFont,
            Margin = new Padding(10, 10, 0, 0),
        };
    }

    /// <summary>把 TrackBar 的默认灰白外观换成深色。</summary>
    public static void StyleTrack(TrackBar tb)
    {
        tb.BackColor = PanelBack;
        tb.ForeColor = Accent;
    }

    /// <summary>顶部/底部分隔线。</summary>
    public static Panel MakeDivider() => new()
    {
        Dock = DockStyle.Bottom,
        Height = 1,
        BackColor = Line,
    };

    /// <summary>圆角矩形路径（菜单按钮、HUD 等公用）。</summary>
    public static GraphicsPath RoundedPath(Rectangle r, int radius)
    {
        int d = radius * 2;
        if (d <= 0 || r.Width <= d || r.Height <= d)
        {
            var flat = new GraphicsPath();
            flat.AddRectangle(r);
            return flat;
        }
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    /// <summary>
    /// 自绘圆角按钮：统一深色界面下的按钮观感（默认 Flat 按钮是直角、hover 也不明显）。
    /// 颜色仍从 BackColor / ForeColor / FlatAppearance 读取，所以调用方照旧改属性即可。
    /// </summary>
    internal sealed class RoundedButton : Button
    {
        private bool _hover, _down;

        public RoundedButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _down = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
        protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        protected override void OnBackColorChanged(EventArgs e) { Invalidate(); base.OnBackColorChanged(e); }
        protected override void OnForeColorChanged(EventArgs e) { Invalidate(); base.OnForeColorChanged(e); }
        protected override void OnTextChanged(EventArgs e) { Invalidate(); base.OnTextChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(ParentBack(this));

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color back = BackColor;
            Color border = FlatAppearance.BorderColor;
            if (!Enabled) { back = SectionBack; border = Line; }
            else if (_down) { back = FlatAppearance.MouseDownBackColor; border = Accent; }
            else if (_hover) { back = FlatAppearance.MouseOverBackColor; border = Accent; }

            using var path = RoundedPath(r, 5);
            using var brush = new SolidBrush(back);
            using var pen = new Pen(border);
            g.FillPath(brush, path);
            g.DrawPath(pen, path);

            if (Focused && ShowFocusCues)
            {
                using var fr = RoundedPath(Rectangle.Inflate(r, -3, -3), 4);
                using var fp = new Pen(Color.FromArgb(170, Accent));
                g.DrawPath(fp, fr);
            }

            Color fg = Enabled ? ForeColor : TextDim;
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, fg,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    /// <summary>
    /// 掌机三大金刚键的小图标。用 GDI 直接画，不依赖系统字体里有没有对应字形
    /// （Segoe MDL2 在部分精简系统上缺失，缺字时按钮会变成方块，比没图标更糟）。
    /// </summary>
    public static Bitmap MakeKeyGlyph(string kind, int size = 16, Color? color = null)
    {
        var bmp = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);
        var c = color ?? Text;
        using var pen = new Pen(c, 1.7f) { LineJoin = LineJoin.Round, StartCap = LineCap.Round, EndCap = LineCap.Round };
        float s = size;
        switch (kind)
        {
            case "back":      // 向左尖角
                g.DrawLines(pen, new[] { new PointF(s * .62f, s * .20f), new PointF(s * .34f, s * .50f), new PointF(s * .62f, s * .80f) });
                break;
            case "home":      // 屋顶 + 房体
                g.DrawLines(pen, new[] { new PointF(s * .18f, s * .52f), new PointF(s * .50f, s * .20f), new PointF(s * .82f, s * .52f) });
                g.DrawRectangle(pen, s * .30f, s * .50f, s * .40f, s * .32f);
                break;
            default:          // recents：两张叠起来的卡片
                g.DrawRectangle(pen, s * .20f, s * .26f, s * .42f, s * .50f);
                g.DrawRectangle(pen, s * .40f, s * .44f, s * .42f, s * .40f);
                break;
        }
        return bmp;
    }

    /// <summary>
    /// 性能 HUD（参考 NVIDIA / Steam Deck 性能覆盖层的布局）：
    /// 小号灰色标签 + 大号数值，三栏（帧率 / 延迟 / 码率）用颜色分级（绿=正常 黄=注意 红=偏高）；
    /// 下方两行细节（分辨率/解码/上屏/峰值 与 音缓冲/丢包）+ 最近 60 次延迟的迷你曲线。
    /// 整块自绘（不用子 Label），数值变化不会引起布局跳动。
    /// </summary>
    public sealed class HudPanel : Form
    {
        // 450：底下那行参数加上“· 超分”后也要放得下不被省略号截掉
        private const int HudW = 450;
        // HUD 整体透明度（0~255）：越小越透；170 ≈ 67% 不透明
        private const byte HudAlpha = 170;
        private readonly int _rowH;
        private readonly int _hudH, _curveY;
        private double _fps, _lat, _latMax, _dec, _ren, _bitrate;
        private long _drop;
        private int _audioMs, _w, _h;
        private string _fgInfo = "", _cfgInfo = "";
        private readonly List<double> _hist = new();

        public HudPanel()
        {
            // HUD 必须是独立的无边框分层窗口（顶层窗口）才能真的透出下面的 D3D 画面；
            // 子控件设 WS_EX_LAYERED 在 WinForms 面板上不生效（要么不显示要么不透）。
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = Color.FromArgb(14, 16, 20);
            DoubleBuffered = true;
            _rowH = TextRenderer.MeasureText("帧hp", HudSmallFont, Size.Empty, TextFormatFlags.NoPadding).Height + 3;
            _curveY = 56 + 4 * _rowH + 4;
            _hudH = _curveY + 13 + 7;
            Size = new Size(HudW, _hudH);
            Visible = false;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                // 分层透明 + 工具窗（不进任务栏/Alt-Tab）+ 不抢焦点 + 鼠标穿透
                cp.ExStyle |= 0x80000 | 0x80 | 0x08000000 | 0x20;
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            MakeLayered(this, HudAlpha);
        }

        public void SetData(double fps, double latMs, double latMaxMs, double decMs, double renMs, double bitrateMbps,
                            long drop, int audioMs, int w, int h, string fgInfo, string cfgInfo)
        {
            _fps = fps; _lat = latMs; _latMax = latMaxMs; _dec = decMs; _ren = renMs; _bitrate = bitrateMbps;
            _drop = drop; _audioMs = audioMs; _w = w; _h = h;
            _fgInfo = fgInfo; _cfgInfo = cfgInfo;
            _hist.Add(latMs);
            if (_hist.Count > 60) _hist.RemoveAt(0);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            // 整块深色底（透明度由分层窗口的 HudAlpha 控制）+ 细边框
            using (var bg = new SolidBrush(Color.FromArgb(14, 16, 20)))
                g.FillRectangle(bg, r);
            using (var path = RoundedPath(r, 8))
            using (var edge = new Pen(Color.FromArgb(90, Line.R, Line.G, Line.B)))
                g.DrawPath(edge, path);

            Color fpsColor = _fps >= 55 ? Value : _fps >= 30 ? Warn : Bad;
            Color latColor = _lat <= 80 ? Value : _lat <= 200 ? Warn : Bad;

            // 三栏主指标：帧率 / 延迟 / 码率
            int colW = (Width - 20) / 3;
            Metric(g, 12, 8, Lang.T("帧率", "FPS"), _fps.ToString("0"), "", fpsColor);
            Metric(g, 12 + colW, 8, Lang.T("延迟", "LATENCY"), _lat.ToString("0.0"), "ms", latColor);
            Metric(g, 12 + colW * 2, 8, Lang.T("码率", "BITRATE"), _bitrate.ToString("0.0"), "Mbps", _bitrate > 0 ? Value : TextDim);

            using (var pen = new Pen(Color.FromArgb(70, Line.R, Line.G, Line.B)))
                g.DrawLine(pen, 12, 51, Width - 12, 51);

            // 细节四行：视频链 / 音频与网络 / 当前补帧设置 / 当前画面参数（每行按实测字高排，不重叠不截字）
            var textFlags = TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            void RowText(int idx, string text, Color color) =>
                TextRenderer.DrawText(g, text, HudSmallFont, new Rectangle(12, 56 + idx * _rowH, Width - 24, _rowH), color, textFlags);

            RowText(0, Lang.F("{0}×{1}  解码 {2}ms  上屏 {3}ms  峰值 {4}ms",
                "{0}×{1}  Dec {2}ms  Ren {3}ms  Max {4}ms",
                _w, _h, _dec.ToString("0.0"), _ren.ToString("0.0"), _latMax.ToString("0")), TextDim);
            RowText(1, Lang.F("音缓冲 {0}ms  丢包 {1}", "Audio buffer {0}ms  Dropped {1}", _audioMs, _drop), TextDim);
            RowText(2, _fgInfo, Accent);
            RowText(3, _cfgInfo, TextDim);

            // 最近 60 次延迟的迷你曲线
            var plot = new Rectangle(12, _curveY, Width - 24, 11);
            if (_hist.Count >= 2)
            {
                double max = Math.Max(20, _hist.Max());
                using var lp = new Pen(latColor, 1.3f);
                var pts = new PointF[_hist.Count];
                for (int i = 0; i < _hist.Count; i++)
                {
                    float x = plot.Left + plot.Width * i / 59f;
                    float y = plot.Bottom - (float)(_hist[i] / max * plot.Height);
                    pts[i] = new PointF(x, Math.Clamp(y, plot.Top, plot.Bottom));
                }
                g.DrawLines(lp, pts);
            }
        }

        private static void Metric(Graphics g, int x, int y, string label, string value, string unit, Color color)
        {
            TextRenderer.DrawText(g, label, HudLabelFont, new Point(x, y), TextDim, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, value, HudValueFont, new Point(x, y + 12), color, TextFormatFlags.NoPadding);
            if (unit.Length > 0)
            {
                var sz = TextRenderer.MeasureText(g, value, HudValueFont, new Size(int.MaxValue, int.MaxValue), TextFormatFlags.NoPadding);
                TextRenderer.DrawText(g, unit, HudUnitFont, new Point(x + sz.Width + 2, y + 25), TextDim, TextFormatFlags.NoPadding);
            }
        }
    }
}
