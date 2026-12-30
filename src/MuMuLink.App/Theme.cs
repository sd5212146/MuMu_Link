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

    public static Button MakeButton(string text, int w, bool primary = false)
    {
        var b = new RoundedButton
        {
            Text = text,
            Size = new Size(w, 30),
            BackColor = primary ? AccentStrong : ControlBack,
            ForeColor = primary ? Color.White : Text,
            Font = UiFont,
            Margin = new Padding(5, 3, 0, 0),
            TextAlign = ContentAlignment.MiddleCenter,
        };
        b.FlatAppearance.BorderColor = primary ? Accent : Line;
        b.FlatAppearance.BorderSize = 1;
        b.FlatAppearance.MouseOverBackColor = primary ? Accent : ControlHover;
        b.FlatAppearance.MouseDownBackColor = ControlBack;
        return b;
    }

    public static ComboBox MakeCombo(int w)
    {
        var c = new ComboBox
        {
            DropDownStyle = ComboBoxStyle.DropDownList,
            FlatStyle = FlatStyle.Flat,
            Size = new Size(w, 30),
            BackColor = ControlBack,
            ForeColor = Text,
            Font = UiFont,
            Margin = new Padding(5, 3, 0, 0),
        };
        return c;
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
            Color parentBack = Parent != null && Parent.BackColor != Color.Transparent ? Parent.BackColor : WindowBack;
            g.Clear(parentBack);

            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Color back = BackColor;
            Color border = FlatAppearance.BorderColor;
            if (!Enabled) { back = SectionBack; border = Line; }
            else if (_down) back = FlatAppearance.MouseDownBackColor;
            else if (_hover) back = FlatAppearance.MouseOverBackColor;

            using var path = RoundedPath(r, 6);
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
    public sealed class HudPanel : Panel
    {
        private const int HudW = 396, HudH = 112;
        private double _fps, _lat, _latMax, _dec, _ren, _bitrate;
        private long _drop;
        private int _audioMs, _w, _h;
        private readonly List<double> _hist = new();

        public HudPanel()
        {
            BackColor = Color.Transparent;
            DoubleBuffered = true;
            Size = new Size(HudW, HudH);
            Visible = false;
        }

        public void SetData(double fps, double latMs, double latMaxMs, double decMs, double renMs, double bitrateMbps,
                            long drop, int audioMs, int w, int h)
        {
            _fps = fps; _lat = latMs; _latMax = latMaxMs; _dec = decMs; _ren = renMs; _bitrate = bitrateMbps;
            _drop = drop; _audioMs = audioMs; _w = w; _h = h;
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
            using (var path = RoundedPath(r, 8))
            using (var bg = new SolidBrush(Color.FromArgb(204, 14, 16, 20)))
            using (var edge = new Pen(Color.FromArgb(110, Line.R, Line.G, Line.B)))
            {
                g.FillPath(bg, path);
                g.DrawPath(edge, path);
            }

            Color fpsColor = _fps >= 55 ? Value : _fps >= 30 ? Warn : Bad;
            Color latColor = _lat <= 80 ? Value : _lat <= 200 ? Warn : Bad;

            // 三栏主指标：帧率 / 延迟 / 码率
            int colW = (Width - 20) / 3;
            Metric(g, 12, 8, Lang.T("帧率", "FPS"), _fps.ToString("0"), "", fpsColor);
            Metric(g, 12 + colW, 8, Lang.T("延迟", "LATENCY"), _lat.ToString("0.0"), "ms", latColor);
            Metric(g, 12 + colW * 2, 8, Lang.T("码率", "BITRATE"), _bitrate.ToString("0.0"), "Mbps", _bitrate > 0 ? Value : TextDim);

            using (var pen = new Pen(Color.FromArgb(70, Line.R, Line.G, Line.B)))
                g.DrawLine(pen, 12, 51, Width - 12, 51);

            // 细节两行：视频链 / 音频与网络
            string lineA = Lang.F("{0}×{1}  解码 {2}ms  上屏 {3}ms  峰值 {4}ms",
                "{0}×{1}  Dec {2}ms  Ren {3}ms  Max {4}ms",
                _w, _h, _dec.ToString("0.0"), _ren.ToString("0.0"), _latMax.ToString("0"));
            string lineB = Lang.F("音缓冲 {0}ms  丢包 {1}", "Audio buffer {0}ms  Dropped {1}", _audioMs, _drop);
            TextRenderer.DrawText(g, lineA, HudSmallFont, new Point(12, 56), TextDim, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(g, lineB, HudSmallFont, new Point(12, 72), TextDim, TextFormatFlags.NoPadding);

            // 最近 60 次延迟的迷你曲线
            var plot = new Rectangle(12, 91, Width - 24, 11);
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
