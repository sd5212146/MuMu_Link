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
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint |
                 ControlStyles.Opaque | ControlStyles.OptimizedDoubleBuffer |
                 ControlStyles.ResizeRedraw, true);
        DoubleBuffered = false;
        BackColor = System.Drawing.Color.Black;
        TabStop = true;
        // 关掉输入法：画面区只收原始键码（否则开着中文输入法时按 J 会被拦成 ProcessKey，键盘当手柄/键盘传掌机都失效）
        ImeMode = ImeMode.Disable;
        _busyTimer.Tick += (_, _) =>
        {
            if (Busy) Invalidate();
            else _busyTimer.Stop();
        };
    }

    // ---------------- 连接等待状态 ----------------

    /// <summary>进入“正在处理”状态：旋转圈 + 标题 + 当前步骤 + 可选步骤清单/备注 + 已等待秒数。</summary>
    public void SetBusy(string title, string step, string note = "", string[]? steps = null, int stepIndex = -1)
    {
        if (!Busy)
        {
            Busy = true;
            _busySw.Restart();
            _busyTimer.Start();
        }
        BusyTitle = title ?? "";
        BusyStep = step ?? "";
        BusyNote = note ?? "";
        _busySteps = steps ?? Array.Empty<string>();
        _busyStepIndex = stepIndex;
        ShowHint = false;
        Invalidate();
    }

    /// <summary>只更新当前步骤（不重置已等待时间）。</summary>
    public void UpdateBusy(string? step = null, int? stepIndex = null, string? note = null,
                           string? title = null, string[]? steps = null)
    {
        if (!Busy) return;
        if (step != null) BusyStep = step;
        if (stepIndex.HasValue) _busyStepIndex = stepIndex.Value;
        if (note != null) BusyNote = note;
        if (title != null) BusyTitle = title;
        if (steps != null) _busySteps = steps;
        Invalidate();
    }

    public void ClearBusy()
    {
        if (!Busy) return;
        Busy = false;
        _busyTimer.Stop();
        _busySw.Stop();
        Invalidate();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _busyTimer.Stop();
            _busyTimer.Dispose();
        }
        base.Dispose(disposing);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // 未连接时画个底色 + 提示，其余交给 GPU
        e.Graphics.Clear(BackColor);
        if (Busy)
        {
            DrawBusy(e.Graphics);
            return;
        }
        if (!ShowHint || HintTitle.Length == 0) return;

        int cy = Math.Max(0, ClientSize.Height / 2);
        var r1 = new System.Drawing.Rectangle(0, cy - 52, ClientSize.Width, 36);
        var r2 = new System.Drawing.Rectangle(48, cy - 10, Math.Max(120, ClientSize.Width - 96), 84);
        const TextFormatFlags center = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter;

        TextRenderer.DrawText(e.Graphics, HintTitle, HintTitleFont, r1,
                              System.Drawing.Color.FromArgb(210, 216, 224), center);
        if (HintLines.Length > 0)
            TextRenderer.DrawText(e.Graphics, HintLines, HintBodyFont, r2,
                                  System.Drawing.Color.FromArgb(150, 158, 170),
                                  center | TextFormatFlags.WordBreak);
    }

    private void DrawBusy(Graphics g)
    {
        int w = ClientSize.Width, h = ClientSize.Height;
        if (w <= 0 || h <= 0) return;
        int cx = w / 2;

        bool hasSteps = _busySteps.Length > 0;
        bool hasNote = BusyNote.Length > 0;
        int blockH = 40 + 10 + 30 + 6 + 26;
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
