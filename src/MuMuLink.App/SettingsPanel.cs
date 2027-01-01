using MuMuLink.Core.Config;
using MuMuLink.Core.Scrcpy;

namespace MuMuLink.App;

/// <summary>分组标题：左侧一条主题色竖条 + 加粗文字，代替整块灰底，看着更干净。</summary>
internal sealed class SectionLabel : Label
{
    public SectionLabel()
    {
        ForeColor = Theme.Accent;
        Font = Theme.UiBold;
        TextAlign = ContentAlignment.MiddleLeft;
        BackColor = System.Drawing.Color.Transparent;
        Padding = new Padding(12, 0, 0, 0);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        e.Graphics.Clear(Theme.PanelBack);
        using var b = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(b, 2, (Height - 14) / 2, 3, 14);
        using var line = new Pen(System.Drawing.Color.FromArgb(60, Theme.Line.R, Theme.Line.G, Theme.Line.B));
        e.Graphics.DrawLine(line, 12, Height - 1, Width - 1, Height - 1);
        base.OnPaint(e);
    }
}

/// <summary>
/// 分组内的小标题（比 SectionLabel 弱一档）：浅底横条 + 左侧主题色小竖条。
/// 用来在同一个分组里再切小区块（例如帧生成分组下的「小黄鸭 / 帧混合 / 内置光流」三套设置）。
/// </summary>
internal sealed class SubLabel : Label
{
    public SubLabel()
    {
        ForeColor = Theme.Text;
        Font = Theme.UiBold;
        TextAlign = ContentAlignment.MiddleLeft;
        BackColor = System.Drawing.Color.Transparent;
        Padding = new Padding(12, 0, 0, 0);
        AutoEllipsis = true;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        // 底色比面板亮一档（BarBack 与 PanelBack 差得太小，看不出是一条带），左加一条主题色短竖条
        e.Graphics.Clear(Theme.SectionBack);
        using var b = new SolidBrush(Theme.Accent);
        e.Graphics.FillRectangle(b, 5, (Height - 12) / 2, 2, 12);
        base.OnPaint(e);
    }
}

/// <summary>
/// 右侧参数面板：按"画面 / 声音 / 操作 / 显示 / 掌机行为"分组，滑块带实时数值。
/// 标签列按文字自动定宽（不再写死像素宽，中文英文都不会被截断）；
/// 每一行都有鼠标悬停的人话解释。
/// </summary>
public sealed class SettingsPanel : Panel
{
    private const int ValueW = 56;
    // 行高 32：控件高 26，上下各留 3，行与行之间留 6px 空隙，按钮/下拉不会贴在一起
    private const int RowH = 32;
    // 398：右侧面板宽 452，减去左右内边距和可能的竖向滚动条（26）后仍能放下，不会出现横向滚动条；
    // 弹窗（SettingsForm）会把 RowWidth 调大，免得下拉框/长标签被截断。
    private int _rowW = 398;
    /// <summary>每行内容宽度（默认按右侧面板 452 宽算；弹窗里由 SettingsForm 改成列宽 - 46）。</summary>
    public int RowWidth { get => _rowW; set => _rowW = value; }

    private readonly Dictionary<string, Control> _byKey = new();
    private readonly FlowLayoutPanel _flow;
    private readonly ToolTip _tip = new() { AutoPopDelay = 12000, InitialDelay = 200, ReshowDelay = 80 };

    public event Action? Changed;

    public SettingsPanel()
    {
        Dock = DockStyle.Right;
        Width = 452;
        BackColor = Theme.PanelBack;
        Padding = new Padding(10, 6, 6, 8);
        BorderStyle = BorderStyle.None;

        // 用自上而下的 FlowLayoutPanel 保证“标题在上、内容在下”的顺序（Dock=Top 会把后加的顶到最上面）
        _flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = System.Drawing.Color.Transparent,
            Padding = new Padding(0),
        };
        Controls.Add(_flow);
        Theme.EnableDarkScrollbars(_flow);
    }

    public TableLayoutPanel AddSection(string title)
    {
        var head = new SectionLabel
        {
            Text = title,
            AutoSize = false,
            Height = 28,
            Width = _rowW,
            Margin = new Padding(0, 10, 0, 3),
        };
        _flow.Controls.Add(head);

        // 固定三列：标签列宽按实际文字实测统一（同列所有分组对齐），输入列撑满，数值列 56
        var t = new TableLayoutPanel
        {
            Width = _rowW,
            ColumnCount = 3,
            RowCount = 0,
            // 不用 AutoSize（它会把表缩到内容宽度，下拉框就变得很短）：
            // 宽固定 RowW，高由 Row() 按行数设置
            AutoSize = false,
            BackColor = System.Drawing.Color.Transparent,
            Padding = new Padding(2, 2, 2, 4),
            Margin = new Padding(0),
        };
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, _labelColW));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        t.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, ValueW));
        _flow.Controls.Add(t);
        return t;
    }

    // 各表格统一的标签列宽：新标签更长时全部同步变宽，避免各分组文字/控件错位
    private float _labelColW = 132f;

    private void Row(TableLayoutPanel t, string label, Control input, Label value, string? tip = null)
    {
        int r = t.RowCount;
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, RowH));
        var name = new Label
        {
            Text = label,
            AutoSize = true,
            Anchor = AnchorStyles.Left,
            ForeColor = Theme.Text,
            TextAlign = ContentAlignment.MiddleLeft,
            Font = Theme.UiFont,
            Margin = new Padding(2, 0, 14, 0),
        };
        // 用 AutoSize 标签自己的 PreferredSize 测宽：MeasureText 传 int.MaxValue 当宽度在高 DPI 下会偏小 20~30px，
        // 导致标签列估窄、最后一个字被裁（项目老坑，见 DEV/MEMORY.md）
        int needW = name.PreferredSize.Width + 22;
        if (needW > _labelColW)
        {
            _labelColW = needW;
            foreach (Control c in _flow.Controls)
                if (c is TableLayoutPanel other && other.ColumnStyles.Count > 0)
                    other.ColumnStyles[0].Width = _labelColW;
        }
        t.Controls.Add(name, 0, r);
        input.Anchor = AnchorStyles.Left | AnchorStyles.Right;
        t.Controls.Add(input, 1, r);
        // 下拉框、按钮、只读状态文字右边没有数值要显示，直接横跨两列占满剩余宽度，
        // 否则文字会被截断成 "H.265（默…"。
        bool span = input is ComboBox or Button or Label;
        if (span)
        {
            t.SetColumnSpan(input, 2);
        }
        else
        {
            value.Anchor = AnchorStyles.Left | AnchorStyles.Right;
            value.ForeColor = Theme.Value;
            value.TextAlign = ContentAlignment.MiddleRight;
            value.Font = Theme.Mono;
            t.Controls.Add(value, 2, r);
        }
        t.RowCount = r + 1;
        UpdateTableHeight(t);

        // 鼠标停上去就用人话解释这一行是干什么的
        if (!string.IsNullOrEmpty(tip))
        {
            _tip.SetToolTip(name, tip!);
            _tip.SetToolTip(input, tip!);
            if (!span) _tip.SetToolTip(value, tip!);
        }
    }

    private TrackBar MakeTrack(int min, int max, int val)
    {
        return new TrackBar
        {
            Minimum = min,
            Maximum = max,
            Value = Math.Clamp(val, min, max),
            TickStyle = TickStyle.None,
            Height = 30,
            BackColor = Theme.PanelBack,
            SmallChange = 1,
            AutoSize = false,
        };
    }

    private Label MakeValue() => new() { AutoSize = false, Text = "" };

    /// <summary>表格实际高度：按 RowStyles 累加（有非 32 高的小标题行、空行，不能按行数乘 RowH）。</summary>
    private static void UpdateTableHeight(TableLayoutPanel t)
    {
        int h = t.Padding.Top + t.Padding.Bottom;
        foreach (RowStyle rs in t.RowStyles) h += (int)rs.Height;
        t.Height = h;
    }

    /// <summary>
    /// 分组内的小标题（例如「① 小黄鸭（Lossless.dll）」）：上面自动垫一段空白，让不同方案的设置明显隔开。
    /// </summary>
    public void AddGroupHead(TableLayoutPanel t, string title, string? tip = null)
    {
        AddGap(t, 8);
        int r = t.RowCount;
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, 24));
        var head = new SubLabel
        {
            Text = title,
            AutoSize = false,
            Dock = DockStyle.Fill,
            Margin = new Padding(2, 0, 0, 0),
        };
        t.Controls.Add(head, 0, r);
        t.SetColumnSpan(head, 3);
        t.RowCount = r + 1;
        UpdateTableHeight(t);
        if (!string.IsNullOrEmpty(tip)) _tip.SetToolTip(head, tip!);
    }

    /// <summary>分组内的一段空白行（把两组设置隔开）。</summary>
    public void AddGap(TableLayoutPanel t, int h = 8)
    {
        t.RowStyles.Add(new RowStyle(SizeType.Absolute, h));
        t.RowCount = t.RowCount + 1;
        UpdateTableHeight(t);
    }

    /// <summary>弹窗里额外加一行：左边标签，右边放按钮等固定宽度控件（不拉伸）。</summary>
    public void AddActionRow(TableLayoutPanel t, string label, Control control, string? tip = null)
    {
        Row(t, label, control, MakeValue(), tip);
        control.Anchor = AnchorStyles.Left;
    }

    /// <summary>弹窗里额外加一行只读状态文字（如「正在使用 xxx.dll」），颜色由调用方定。</summary>
    public Label AddExtraStatus(TableLayoutPanel t, string label, string text, string? tip = null)
    {
        var lbl = new Label
        {
            Text = text,
            AutoSize = false,
            AutoEllipsis = true,
            ForeColor = Theme.Value,
            Font = Theme.UiFont,
            TextAlign = ContentAlignment.MiddleLeft,
            Margin = new Padding(0),
        };
        Row(t, label, lbl, MakeValue(), tip);
        t.SetColumnSpan(lbl, 2);
        return lbl;
    }

    /// <summary>弹窗里额外加一个开关行（不进 _byKey，改完由回调自己处理）。</summary>
    public CheckBox AddExtraCheck(TableLayoutPanel t, string label, bool val, Action<bool> onChanged, string? tip = null)
    {
        var cb = new CheckBox
        {
            Text = "",
            Checked = val,
            AutoSize = false,
            ForeColor = Theme.Text,
            BackColor = System.Drawing.Color.Transparent,
            Anchor = AnchorStyles.Left,
            Size = new Size(22, 22),
        };
        cb.CheckedChanged += (_, _) => { if (!_suppress) onChanged(cb.Checked); };
        Row(t, label, cb, MakeValue(), tip);
        return cb;
    }

    /// <summary>弹窗里额外加一个下拉选择行（不进 _byKey，改完由回调自己处理）。</summary>
    public ComboBox AddExtraCombo(TableLayoutPanel t, string label, string[] items, int idx, Action<int> onChanged, string? tip = null)
    {
        var cmb = Theme.MakeCombo(0);
        cmb.Items.AddRange(items);
        cmb.SelectedIndex = Math.Clamp(idx, 0, items.Length - 1);
        cmb.SelectedIndexChanged += (_, _) => { if (!_suppress) onChanged(cmb.SelectedIndex); };
        Row(t, label, cmb, MakeValue(), tip);
        return cmb;
    }

    /// <summary>
    /// 内容实际需要的高度：弹窗按它决定高度，避免只有几行却空一大截。
    /// 不依赖布局引擎（弹窗构造函数里控件还没取句柄，AutoSize 算不准）：
    /// 行高全部由 Row() / AddGroupHead() / AddGap() 写进 RowStyles，直接累加。
    /// </summary>
    public int ContentHeight
    {
        get
        {
            int y = Padding.Top + _flow.Padding.Top;
            foreach (Control c in _flow.Controls)
            {
                int h;
                if (c is TableLayoutPanel t)
                {
                    h = t.Padding.Top + t.Padding.Bottom;
                    foreach (RowStyle rs in t.RowStyles)
                        h += (int)rs.Height;
                }
                else h = c.Height;
                y += h + c.Margin.Top + c.Margin.Bottom;
            }
            return y + _flow.Padding.Bottom + Padding.Bottom + 4;
        }
    }

    /// <summary>面板里是否有某项设置（弹窗只建了部分分组时用来判断）。</summary>
    public bool HasSetting(string key) => _byKey.ContainsKey(key);

    /// <summary>滑块行。滑块本身存整数，除以 divisor 得到真实值；比如 0-100 代表 0-1.0。</summary>
    private void Slider(TableLayoutPanel t, string key, string label, int min, int max, double real, double divisor,
                        string fmt, string? tip = null)
    {
        var tb = MakeTrack(min, max, (int)Math.Round(real * divisor));
        tb.Name = key;
        var lb = MakeValue();
        _scale[key] = divisor;
        lb.Text = tb.Value.ToString(fmt);
        tb.ValueChanged += (_, _) =>
        {
            double v = tb.Value / divisor;
            lb.Text = tb.Value.ToString(fmt);
            if (!_suppress) { Changed?.Invoke(); }
        };
        _byKey[key] = tb;
        _byKey[key + "_fmt"] = lb;
        Row(t, label, tb, lb, tip);
    }

    private readonly Dictionary<string, double> _scale = new();

    private void Check(TableLayoutPanel t, string key, string label, bool val, string? tip = null)
    {
        var cb = new CheckBox
        {
            Text = "",
            Checked = val,
            AutoSize = false,
            ForeColor = Theme.Text,
            BackColor = System.Drawing.Color.Transparent,
            Anchor = AnchorStyles.Left,
            Size = new Size(22, 22),
        };
        cb.CheckedChanged += (_, _) => { if (_suppress) return; Changed?.Invoke(); };
        _byKey[key] = cb;
        Row(t, label, cb, MakeValue(), tip);
    }

    private void Combo(TableLayoutPanel t, string key, string label, string[] items, int idx, string? tip = null)
    {
        var cmb = Theme.MakeCombo(0);
        cmb.Items.AddRange(items);
        cmb.SelectedIndex = Math.Clamp(idx, 0, items.Length - 1);
        cmb.SelectedIndexChanged += (_, _) => { if (_suppress) return; Changed?.Invoke(); };
        _byKey[key] = cmb;
        Row(t, label, cmb, MakeValue(), tip);
    }

    // ---------------- 构建 ----------------

    /// <summary>构建面板。不传参数则建立全部五组；只传部分组时可用于单独的设置弹窗。</summary>
    public void Build(params string[] sections)
    {
        var want = sections.Length == 0
            ? new[] { "画面", "声音", "操作", "显示", "设备" }
            : sections;

        SuspendLayout();
        _flow.Controls.Clear();
        _byKey.Clear();

        if (want.Contains("画面"))
        {
            var s1 = AddSection(Lang.T("画面（改这些要重新连接才生效）", "Video (takes effect after reconnecting)"));
            Combo(s1, "codec", Lang.T("编码方式", "Video codec"),
                new[]
                {
                    Lang.T("H.265（默认）", "H.265 (default)"),
                    Lang.T("H.264（老设备兼容）", "H.264 (compatibility)"),
                    "AV1",
                }, 0,
                Lang.T("掌机把画面压成什么格式。默认 H.265 就够清晰又省带宽；只有遇到不兼容的老设备才换 H.264。",
                       "How the device compresses the video. H.265 works for most cases; use H.264 only for incompatible old devices."));
            Slider(s1, "bitrate", Lang.T("画面数据量（Mbps）", "Video bitrate (Mbps)"), 1, 60, 10, 1.0, "0",
                Lang.T("数值越大越清晰，也越占带宽。日常 6–20 就够；调太高电脑或 WiFi 顶不住反而会卡。",
                       "Higher = sharper but uses more bandwidth. 6–20 Mbps is usually enough; too high may cause stutter."));
            Slider(s1, "fps", Lang.T("每秒帧数（fps）", "Frame rate (fps)"), 15, 120, 60, 1.0, "0",
                Lang.T("60 最流畅（推荐）。画面卡或电脑忙时降到 30 会稳很多。",
                       "60 is smoothest (recommended). Lower to 30 if the PC is busy or video stutters."));
            Slider(s1, "maxsize", Lang.T("最大分辨率（像素）", "Max resolution (px)"), 0, 2160, 0, 1.0, "0",
                Lang.T("0 = 不限制，用掌机原始分辨率。填 720 会更流畅，但画面上的字会变小。",
                       "0 = no limit (device native resolution). 720 is smoother but text becomes smaller."));
            Combo(s1, "orient", Lang.T("画面方向", "Orientation"),
                new[]
                {
                    Lang.T("跟随掌机自动旋转", "Follow device rotation"),
                    Lang.T("正向 0°", "Fixed 0°"),
                    Lang.T("顺时针 90°", "Fixed 90° clockwise"),
                    Lang.T("倒置 180°", "Fixed 180°"),
                    Lang.T("逆时针 270°", "Fixed 270°"),
                }, 0,
                Lang.T("一般选“跟随掌机自动旋转”：横着拿掌机时画面会自动转过来。",
                       "Default follows the device: the picture rotates when you hold it sideways."));
        }

        if (want.Contains("声音"))
        {
            var s2 = AddSection(Lang.T("声音", "Audio"));
            Check(s2, "audio", Lang.T("打开声音", "Enable sound"), true,
                Lang.T("关掉后只有画面、没有声音，画面不受影响。", "Turns off audio only; the picture is unaffected."));
            Slider(s2, "audiobuf", Lang.T("声音缓冲（毫秒）", "Audio buffer (ms)"), 5, 120, 25, 1.0, "0",
                Lang.T("越小声音越跟手。有爆音、断断续续就往大调；声音比画面慢就往小调。",
                       "Smaller = lower delay. Increase if crackling or cutting out; decrease if audio lags behind video."));
            Slider(s2, "audiodelay", Lang.T("声音延后（毫秒）", "Audio delay (ms)"), -300, 300, 0, 1.0, "0",
                Lang.T("只有声音比画面“先到”时才调大。它只能把声音往后推，不能让声音提前。",
                       "Only needed when audio arrives before video. It can only delay audio, not advance it."));
            Slider(s2, "volume", Lang.T("音量（0–100）", "Volume (0–100)"), 0, 100, 1.0, 100.0, "0",
                Lang.T("电脑这边的音量。别忘了掌机自身也有音量，两边都要调够。",
                       "Volume on the PC side. Remember the device has its own volume too."));
        }

        if (want.Contains("操作"))
        {
            var s3 = AddSection(Lang.T("操作", "Controls"));
            Check(s3, "gamepad", Lang.T("使用电脑手柄", "Use PC gamepad"), false,
                Lang.T("把电脑上的手柄当掌机自带手柄用。部分游戏不认虚拟手柄，不生效就用掌机按键或键盘。",
                       "Use your PC controller as the device's built-in gamepad. Some games don't recognize virtual gamepads."));
            Check(s3, "mousetouch", Lang.T("鼠标当手指点屏幕", "Mouse as touch screen"), true,
                Lang.T("勾上后鼠标左键就是手指：点一下是点击，按住拖动是滑动。",
                       "Left mouse button acts as a finger: click = tap, hold and drag = swipe."));
            Check(s3, "showtouch", Lang.T("在掌机上显示触控点", "Show touch indicators"), false,
                Lang.T("在掌机屏幕上画出触点圆点，用来确认点击真的送过去了。",
                       "Draws touch dots on the device screen to confirm taps are delivered."));
            Slider(s3, "deadzone", Lang.T("手柄摇杆灵敏度", "Joystick sensitivity"), 20, 200, 1.0, 100.0, "0",
                Lang.T("只在“使用电脑手柄”打开时有效。数字越大越不容易误触，但轻推摇杆可能没反应。",
                       "Only used when PC gamepad is on. Larger = less accidental drift, but light pushes may not register."));
        }

        if (want.Contains("显示") || want.Contains("超分"))
        {
            // 超分辨率单独成一组标题（显得重要，不搭在「显示」里）；FSR 1.0 唯一可调旋钮是 RCAS 锐度
            var sf = AddSection(Lang.T("超分辨率（FSR 放大）", "Super resolution (FSR)"));
            Check(sf, "fsr", Lang.T("开启超分辨率（FSR）", "Enable super resolution (FSR)"), false,
                Lang.T("把低分辨率画面智能放大到窗口大小，比普通拉伸更清楚、边缘更利（窗口比画面小时不生效）。默认关；「画面→一键设置→画质优先」会自动打开。",
                       "Upscales the low-res picture to the window with edge-aware scaling (sharper than plain stretching; only active when the window is larger than the source). Off by default; turned on by Picture → Quick presets → Best quality."));
            Slider(sf, "fsrsharp", Lang.T("超分锐化", "FSR sharpness"), 0, 100, 0.2, 100.0, "0",
                Lang.T("只在上面的超分开启且窗口比画面大时生效。默认 20 比较自然；觉得边缘不够利就往上加，太高会有白边/颗粒。",
                       "Only used when Super resolution is on and the window is larger than the source. 20 is natural; raise for crisper edges, too high may ring."));
        }

        if (want.Contains("显示"))
        {
            var s4 = AddSection(Lang.T("显示", "Display"));
            Combo(s4, "colormode", Lang.T("色彩范围", "Color range"),
                new[]
                {
                    Lang.T("601 有限", "BT.601 limited"),
                    Lang.T("709 有限（默认）", "BT.709 limited (default)"),
                    Lang.T("709 全范围", "BT.709 full"),
                }, 1,
                Lang.T("画面发灰、黑位发白或颜色过艳时才试这个；三个里选看着顺眼的。",
                       "Adjust only if colors look washed out or over-saturated; pick whichever looks right."));
            Combo(s4, "scale", Lang.T("画面怎么铺满", "Scaling mode"),
                new[]
                {
                    Lang.T("保持比例（留黑边）", "Keep aspect ratio (letterbox)"),
                    Lang.T("铺满窗口（会拉伸）", "Stretch to fill window"),
                    Lang.T("1:1 像素（最清晰）", "1:1 pixels (sharpest)"),
                }, 0,
                Lang.T("怕画面变形就选“保持比例”；想让窗口贴合画面比例，在「画面 → 高级设置…」里勾上“窗口自动匹配画面比例”。",
                       "Keep aspect ratio avoids distortion. To fit the window to the video, enable auto-fit in Picture → Advanced settings…."));
            Check(s4, "vsync", Lang.T("垂直同步（防撕裂）", "V-Sync (anti-tearing)"), false,
                Lang.T("关掉最跟手（延迟最低）。只有快速拖动时画面明显上下错位，才建议打开。",
                       "Off gives the lowest latency. Enable only if tearing is obvious while panning."));
            Check(s4, "tearing", Lang.T("允许画面撕裂", "Allow tearing"), true,
                Lang.T("追求低延迟就保持打开，与上一项配合使用。",
                       "Keep on for lowest latency (works together with V-Sync)."));
            Slider(s4, "bright", Lang.T("亮度", "Brightness"), -50, 50, 0, 100.0, "0",
                Lang.T("纯个人喜好，不影响延迟。", "Personal taste; does not affect latency."));
            Slider(s4, "contrast", Lang.T("对比度", "Contrast"), 50, 200, 1.0, 100.0, "0",
                Lang.T("纯个人喜好，不影响延迟。", "Personal taste; does not affect latency."));
            Slider(s4, "sat", Lang.T("色彩鲜艳度", "Saturation"), 0, 200, 1.0, 100.0, "0",
                Lang.T("调到 0 会变成黑白画面。", "0 makes the picture black and white."));
            // 掌机原生 640x960，拉到 2K/4K 屏上会发虚；这一项就是补高频，0 最柔、100 最锐
            Slider(s4, "sharp", Lang.T("清晰度（补锐）", "Sharpness"), 0, 100, 0.35, 100.0, "0",
                Lang.T("普通模式下觉得画面“发虚”就往上调，立即生效。调太高颗粒会变重（开了超分后锐化改由上面的「超分锐化」管）。",
                       "Increase if the picture looks soft (applies instantly). Too high looks grainy. When Super resolution is on, sharpening is controlled by FSR sharpness above instead."));
        }

        if (want.Contains("设备"))
        {
            var s5 = AddSection(Lang.T("掌机行为", "Device behavior"));
            Check(s5, "stayawake", Lang.T("插着电脑时保持亮屏", "Keep screen on while connected"), true,
                Lang.T("建议打开，否则投屏到一半掌机自动锁屏，画面会变黑。",
                       "Recommended; otherwise the device may sleep and the picture goes black."));
            Check(s5, "poweroff", Lang.T("退出程序时熄灭掌机屏幕", "Turn off device screen on exit"), false,
                Lang.T("退出本程序时顺手熄灭掌机屏幕，省电。",
                       "Turns off the device screen when you exit MuMuLink, to save battery."));
            Check(s5, "autorc", Lang.T("拔线重插后自动重连", "Auto-reconnect after replug"), true,
                Lang.T("线松了、拔了一下，重新插上会自动恢复投屏。",
                       "Automatically restores streaming if the cable is unplugged and plugged back in."));
        }

        ResumeLayout(true);
    }

    public void LoadFrom(LinkProfile p)
    {
        SuppressEvents(true);
        try
        {
            SetCombo("codec", p.VideoCodec switch { VideoCodecName.H264 => 1, VideoCodecName.AV1 => 2, _ => 0 });
            SetSlider("bitrate", p.VideoBitRate / 1_000_000.0, "0");
            SetSlider("fps", p.MaxFps, "0");
            SetSlider("maxsize", p.MaxSize, "0");
            SetCombo("orient", CaptureOrientationIndex(p.CaptureOrientation));
            SetCheck("audio", p.AudioEnabled);
            SetSlider("audiobuf", p.AudioLatencyMs, "0");
            SetSlider("audiodelay", p.AudioDelayMs, "0");
            SetSlider("volume", p.Volume, "0");
            SetCheck("gamepad", p.GamepadEnabled);
            SetCheck("mousetouch", p.MouseAsTouch);
            SetCheck("showtouch", p.ShowTouches);
            SetSlider("deadzone", p.DeadZoneScale, "0");
            SetCombo("colormode", p.ColorMode);
            SetCheck("vsync", p.VSync);
            SetCheck("tearing", p.AllowTearing);
            SetCombo("scale", p.ScaleMode);
            SetSlider("bright", p.Brightness, "0");
            SetSlider("contrast", p.Contrast, "0");
            SetSlider("sat", p.Saturation, "0");
            // SetSlider 内部会再乘除 divisor（100），这里要传原始 0..1 真值，不能再 ×100（否则永远被钉在 100）
            SetSlider("sharp", p.Sharpen, "0");
            SetCheck("fsr", p.FsrEnabled);
            SetSlider("fsrsharp", p.FsrSharpness, "0");
            SetCheck("stayawake", p.StayAwake);
            SetCheck("poweroff", p.PowerOffOnClose);
            SetCheck("autorc", _cfgAutoReconnect);
        }
        finally { SuppressEvents(false); }
    }

    private bool _suppress;
    private void SuppressEvents(bool on) { _suppress = on; }

    private void SetCombo(string key, int idx)
    {
        // 弹窗可能只建了部分分组，取不到 key 就跳过
        if (_byKey.TryGetValue(key, out var c) && c is ComboBox cb && idx >= 0 && idx < cb.Items.Count) cb.SelectedIndex = idx;
    }

    private void SetCheck(string key, bool v)
    {
        if (_byKey.TryGetValue(key, out var c) && c is CheckBox cb) cb.Checked = v;
    }

    private void SetSlider(string key, double real, string fmt)
    {
        if (_byKey.TryGetValue(key, out var cc) && cc is TrackBar tb)
        {
            double divisor = _scale.TryGetValue(key, out var d) ? d : 1.0;
            tb.Value = Math.Clamp((int)Math.Round(real * divisor), tb.Minimum, tb.Maximum);
            if (_byKey.TryGetValue(key + "_fmt", out var lbv) && lbv is Label lb) lb.Text = tb.Value.ToString(fmt);
        }
    }

    /// <summary>把面板当前值写回 profile。弹窗只建了部分分组，所以每一项都要先确认存在，
    /// 否则会把没显示的项误写成 0。</summary>
    public void ApplyTo(LinkProfile p)
    {
        if (Has("codec")) p.VideoCodec = ComboIdx("codec") switch { 1 => VideoCodecName.H264, 2 => VideoCodecName.AV1, _ => VideoCodecName.H265 };
        if (Has("bitrate")) p.VideoBitRate = (int)(TrackVal("bitrate") * 1_000_000);
        if (Has("fps")) p.MaxFps = (int)TrackVal("fps");
        if (Has("maxsize")) p.MaxSize = (int)TrackVal("maxsize");
        if (Has("orient"))
        {
            int oi = ComboIdx("orient");
            p.CaptureOrientation = oi > 0 ? OrientValues[oi] : null;
        }
        if (Has("audio")) p.AudioEnabled = CheckVal("audio");
        if (Has("audiobuf")) p.AudioLatencyMs = (int)TrackVal("audiobuf");
        if (Has("audiodelay")) p.AudioDelayMs = (int)TrackVal("audiodelay");
        p.AudioMaxBufferMs = Math.Max(80, p.AudioLatencyMs * 4);
        if (Has("volume")) p.Volume = (float)TrackVal("volume");
        if (Has("gamepad")) p.GamepadEnabled = CheckVal("gamepad");
        if (Has("mousetouch")) p.MouseAsTouch = CheckVal("mousetouch");
        if (Has("showtouch")) p.ShowTouches = CheckVal("showtouch");
        if (Has("deadzone")) p.DeadZoneScale = (float)TrackVal("deadzone");
        if (Has("colormode")) p.ColorMode = ComboIdx("colormode");
        if (Has("vsync")) p.VSync = CheckVal("vsync");
        if (Has("tearing")) p.AllowTearing = CheckVal("tearing");
        if (Has("scale")) p.ScaleMode = ComboIdx("scale");
        if (Has("bright")) p.Brightness = (float)TrackVal("bright");
        if (Has("contrast")) p.Contrast = (float)TrackVal("contrast");
        if (Has("sat")) p.Saturation = (float)TrackVal("sat");
        if (Has("sharp")) p.Sharpen = (float)TrackVal("sharp");
        if (Has("fsr")) p.FsrEnabled = CheckVal("fsr");
        if (Has("fsrsharp")) p.FsrSharpness = (float)TrackVal("fsrsharp");
        if (Has("stayawake")) p.StayAwake = CheckVal("stayawake");
        if (Has("poweroff")) p.PowerOffOnClose = CheckVal("poweroff");
        if (Has("autorc")) AutoReconnectRequested = CheckVal("autorc");
    }

    private bool Has(string key) => _byKey.ContainsKey(key);

    public bool AutoReconnectRequested { get; private set; } = true;

    public void EnableGamepad(bool on)
    {
        if (_byKey.TryGetValue("gamepad", out var c) && c is CheckBox cb) cb.Checked = on;
    }

    /// <summary>自动重连开关不在 LinkProfile 里，单独透传。</summary>
    public bool _cfgAutoReconnect = true;

    private static readonly string[] OrientValues = { null!, "0", "90", "180", "270" };

    private static int CaptureOrientationIndex(string? v) =>
        Array.IndexOf(OrientValues, v ?? null);

    private int ComboIdx(string k) => _byKey.TryGetValue(k, out var c) && c is ComboBox cb ? cb.SelectedIndex : 0;
    private bool CheckVal(string k) => _byKey.TryGetValue(k, out var c) && c is CheckBox cb && cb.Checked;
    private double TrackVal(string k) => _byKey.TryGetValue(k, out var c) && c is TrackBar t
        ? t.Value / (_scale.TryGetValue(k, out var d) ? d : 1.0)
        : 0;
}
