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

    /// <summary>未连接时在画面区显示的提示。断开后不能只留一张黑屏，得告诉用户下一步点哪。</summary>
    public bool ShowHint { get; set; }
    public string HintTitle { get; set; } = "";
    public string HintLines { get; set; } = "";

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

    private void DrawHint(Graphics g)
    {
        int cy = Math.Max(0, ClientSize.Height / 2);
        var r1 = new System.Drawing.Rectangle(0, cy - 52, ClientSize.Width, 36);
        var r2 = new System.Drawing.Rectangle(48, cy - 10, Math.Max(120, ClientSize.Width - 96), 84);
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

        TextRenderer.DrawText(g, HintTitle, HintTitleFont, r1,
                              System.Drawing.Color.FromArgb(210, 216, 224), center);
        if (HintLines.Length > 0)
            TextRenderer.DrawText(g, HintLines, HintBodyFont, r2,
                                  System.Drawing.Color.FromArgb(150, 158, 170),
                                  center | TextFormatFlags.WordBreak);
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
        int blockH = 40 + 10 + 30 + 6 + 26 + 24;   // +24 给进度条
        if (hasNote) blockH += 24;
        if (hasSteps) blockH += 12 + _busySteps.Length * 26;
        blockH += 10 + 20;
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
        y += 40 + 10;

        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;
        TextRenderer.DrawText(g, BusyTitle, BusyTitleFont, new Rectangle(0, y, w, 30), Theme.Text, center);
        y += 30 + 6;

        // 当前步骤：文字后面的点按节奏变化，让人知道没有卡死
        int dots = 1 + (int)(ms / 340.0 % 3);
        string stepBase = BusyStep.TrimEnd('…', '.', ' ');
        TextRenderer.DrawText(g, stepBase + new string('.', dots), BusyStepFont,
                              new Rectangle(20, y, Math.Max(40, w - 40), 26), Theme.Accent, center);
        y += 26;

        // 进度条：确定进度就按百分比平滑推进 + 流光；不确定（没步骤信息）就来回滑
        const int barH = 8;
        bool determinate = _busyTarget >= 0;
        int pctW = determinate ? 44 : 0;
        int barW = Math.Min(320, Math.Max(120, w - 160 - pctW));
        int totalW = barW + pctW;
        int bx = Math.Max(16, cx - totalW / 2);
        int by = y + 14;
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
            TextRenderer.DrawText(g, pct + "%", BusySmallFont,
                                  new Rectangle(bx + barW + 8, by - 5, pctW, 18), Theme.TextDim,
                                  TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
        }
        g.SmoothingMode = oldSmooth;
        y += 24;

        if (hasNote)
        {
            TextRenderer.DrawText(g, BusyNote, BusySmallFont,
                                  new Rectangle(24, y, Math.Max(40, w - 48), 24), Theme.TextDim,
                                  center | TextFormatFlags.EndEllipsis);
            y += 24;
        }

        if (hasSteps)
        {
            y += 12;
            int listW = 0;
            foreach (var s in _busySteps) listW = Math.Max(listW, 24 + TextRenderer.MeasureText(s, BusyListFont).Width);
            int x = Math.Max(8, cx - listW / 2);
            for (int i = 0; i < _busySteps.Length; i++)
            {
                int rowCy = y + 10;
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
                                      new Rectangle(x + 24, y, Math.Max(40, w - x - 24 - 8), 20),
                                      color, TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y += 26;
            }
        }

        y += 10;
        int sec = (int)_busySw.Elapsed.TotalSeconds;
        TextRenderer.DrawText(g, Lang.F("已等待 {0} 秒", "Elapsed {0}s", sec), BusySmallFont,
                              new Rectangle(0, y, w, 20), Theme.TextDim, center);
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
