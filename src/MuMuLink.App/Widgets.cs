using System.Drawing.Drawing2D;
using MuMuLink.Core.Adb;
using MuMuLink.Core.Config;

namespace MuMuLink.App;

internal static partial class ThemeExtras
{
}

/// <summary>深色菜单/工具条渲染器，避免默认白色 ToolStrip 跟深色界面脱节。</summary>
internal sealed class ToolStripDarkRenderer : ToolStripProfessionalRenderer
{
    private sealed class DarkTable : ProfessionalColorTable
    {
        public override Color MenuItemSelected => Theme.ControlHover;
        public override Color MenuItemBorder => Theme.Accent;
        public override Color MenuBorder => Theme.Line;
        public override Color MenuStripGradientBegin => Theme.BarBack;
        public override Color MenuStripGradientEnd => Theme.BarBack;
        public override Color ToolStripGradientBegin => Theme.BarBack;
        public override Color ToolStripGradientMiddle => Theme.BarBack;
        public override Color ToolStripGradientEnd => Theme.BarBack;
        public override Color ToolStripDropDownBackground => Theme.PanelBack;
        public override Color ImageMarginGradientBegin => Theme.PanelBack;
        public override Color ImageMarginGradientMiddle => Theme.PanelBack;
        public override Color ImageMarginGradientEnd => Theme.PanelBack;
        public override Color SeparatorDark => Theme.Line;
        public override Color SeparatorLight => Theme.Line;
        public override Color MenuItemPressedGradientBegin => Theme.ControlBack;
        public override Color MenuItemPressedGradientEnd => Theme.ControlBack;
    }

    public ToolStripDarkRenderer() : base(new DarkTable()) { RoundedEdges = false; }

    protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
    {
        if (e.Item.Tag as string == "navkey")
            // 金刚键用主题蓝，和普通菜单文字区分开，一眼看出是可点的
            e.TextColor = !e.Item.Enabled ? Theme.TextDim : e.Item.Selected ? Color.White : Theme.Accent;
        else
            e.TextColor = e.Item.Selected ? Color.White : (e.Item.Enabled ? Theme.Text : Theme.TextDim);
        base.OnRenderItemText(e);
    }

    /// <summary>给金刚键画圆角底 + 边框（普通菜单项不走这里）。</summary>
    protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
    {
        if (e.Item.Tag as string != "navkey") { base.OnRenderButtonBackground(e); return; }

        var r = new Rectangle(0, 1, e.Item.Width - 1, e.Item.Height - 3);
        bool on = e.Item.Enabled;
        Color back = !on ? Theme.SectionBack : e.Item.Pressed ? Theme.AccentStrong
                     : e.Item.Selected ? Theme.ControlHover : Theme.ControlBack;
        Color edge = !on ? Theme.Line : e.Item.Selected || e.Item.Pressed ? Theme.Accent : Color.FromArgb(120, Theme.Line.R, Theme.Line.G, Theme.Line.B);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var path = Theme.RoundedPath(r, 6);
        using var b = new SolidBrush(back);
        using var p = new Pen(edge);
        e.Graphics.FillPath(b, path);
        e.Graphics.DrawPath(p, path);
    }

    protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
    {
        e.ArrowColor = Theme.TextDim;
        base.OnRenderArrow(e);
    }
}

/// <summary>一行文字输入框，用于"输入 IP"这类简单提问。</summary>
internal sealed class Prompt
{
    public static string? Show(IWin32Window owner, string question, string title, string initial = "")
    {
        using var f = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(400, 140),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            BackColor = Theme.WindowBack,
            ForeColor = Theme.Text,
            Font = Theme.UiFont,
            AutoScaleMode = AutoScaleMode.None,
        };

        var lbl = new Label
        {
            Text = question,
            AutoSize = false,
            Location = new Point(16, 14),
            Size = new Size(368, 38),
            ForeColor = Theme.Text,
            UseMnemonic = false,
        };
        var box = new TextBox
        {
            Location = new Point(16, 56),
            Width = 368,
            Text = initial,
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var ok = Theme.MakeButton(Lang.T("确定", "OK"), 84, true);
        ok.Location = new Point(216, 100);
        ok.DialogResult = DialogResult.OK;
        var cancel = Theme.MakeButton(Lang.T("取消", "Cancel"), 84);
        cancel.Location = new Point(300, 100);
        cancel.DialogResult = DialogResult.Cancel;
        f.Controls.AddRange(new Control[] { lbl, box, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        Theme.DarkTitleBar(f);

        return f.ShowDialog(owner) == DialogResult.OK ? box.Text : null;
    }
}

/// <summary>
/// 提示框的一个按钮。
/// </summary>
internal readonly record struct NoticeButton(string Text, DialogResult Result, bool Primary = false);

/// <summary>
/// 深色提示/确认框。不能用系统 MessageBox：它是白底白框、按钮还自带“重试(R)”这种助记符，
/// 和深色界面放在一起非常不搭（用户原话“太丑了”）。
/// 排版：正文区固定宽度自动算高，左侧彩色竖标提示级别，下方分隔线 + 按钮右对齐（主按钮最右）。
/// </summary>
internal static class Notice
{
    /// <summary>与 MessageBox.Show 同签名的口，方便把现有调用整体换掉（按钮文字换成中文、按语义重命名）。</summary>
    public static DialogResult Show(IWin32Window owner, string text, string caption,
                                   MessageBoxButtons buttons, MessageBoxIcon icon = MessageBoxIcon.None)
    {
        var list = buttons switch
        {
            MessageBoxButtons.YesNo => new[] { new NoticeButton(Lang.T("取消", "Cancel"), DialogResult.Cancel), new NoticeButton(Lang.T("继续", "Continue"), DialogResult.Yes, true) },
            MessageBoxButtons.YesNoCancel => new[] { new NoticeButton(Lang.T("取消", "Cancel"), DialogResult.Cancel), new NoticeButton(Lang.T("否", "No"), DialogResult.No), new NoticeButton(Lang.T("是", "Yes"), DialogResult.Yes, true) },
            MessageBoxButtons.RetryCancel => new[] { new NoticeButton(Lang.T("取消", "Cancel"), DialogResult.Cancel), new NoticeButton(Lang.T("我再查一次", "Check again"), DialogResult.Retry, true) },
            MessageBoxButtons.OKCancel => new[] { new NoticeButton(Lang.T("取消", "Cancel"), DialogResult.Cancel), new NoticeButton(Lang.T("确定", "OK"), DialogResult.OK, true) },
            _ => new[] { new NoticeButton(Lang.T("知道了", "OK"), DialogResult.OK, true) },
        };
        var accent = icon switch
        {
            MessageBoxIcon.Warning => Theme.Warn,
            MessageBoxIcon.Error => Theme.Bad,
            _ => Theme.Accent,
        };
        return Show(owner, caption, text, accent, list);
    }

    public static DialogResult Show(IWin32Window owner, string title, string body,
                                   params NoticeButton[] buttons)
        => Show(owner, title, body, Theme.Accent, buttons);

    private static DialogResult Show(IWin32Window owner, string title, string body, System.Drawing.Color accent,
                                     IReadOnlyList<NoticeButton> buttons)
    {
        // 正文区固定宽度，高度按实际排版量（中英文都准）；不再写死窗口大小导致文字被截
        const int textW = 470, padL = 34, padR = 26, padT = 22;
        var bodyFont = new Font(Theme.UiFont.FontFamily, 10.2f);
        var measured = TextRenderer.MeasureText(body, bodyFont, new Size(textW, 0),
                                                TextFormatFlags.WordBreak | TextFormatFlags.NoPadding);
        int textH = Math.Max(20, measured.Height) + 8;
        int sepY = padT + textH + 14;
        int btnY = sepY + 16;
        int clientW = padL + textW + padR;

        using var f = new Form
        {
            Text = title,
            FormBorderStyle = FormBorderStyle.FixedDialog,
            MaximizeBox = false,
            MinimizeBox = false,
            ShowIcon = false,
            ShowInTaskbar = false,
            StartPosition = FormStartPosition.CenterParent,
            BackColor = Theme.WindowBack,
            ForeColor = Theme.Text,
            Font = Theme.UiFont,
            AutoScaleMode = AutoScaleMode.None,
            ClientSize = new Size(clientW, btnY + 30 + 20),
        };

        // 左侧一条主题色竖标，顺便把“提醒/警告/错误”用颜色区分开
        var bar = new Panel
        {
            BackColor = accent,
            Location = new Point(16, padT + 2),
            Size = new Size(3, Math.Max(20, textH - 6)),
        };
        var lbl = new Label
        {
            Text = body,
            Font = bodyFont,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            AutoSize = false,
            UseMnemonic = false,
            Location = new Point(padL, padT),
            Size = new Size(textW, textH),
        };
        var sep = new Panel
        {
            BackColor = Theme.Line,
            Location = new Point(16, sepY),
            Size = new Size(clientW - 32, 1),
        };

        // 按钮从右向左排：主按钮放最右边
        int right = clientW - 20;
        Button? primary = null;
        for (int i = buttons.Count - 1; i >= 0; i--)
        {
            var spec = buttons[i];
            int w = Math.Max(84, (int)Math.Ceiling(spec.Text.Length * (spec.Text.Any(c => c > 127) ? 15.0 : 8.2)) + 28);
            var b = Theme.MakeButton(spec.Text, w, spec.Primary);
            b.Location = new Point(right - w, btnY);
            b.DialogResult = spec.Result;
            b.Click += (_, _) => f.DialogResult = spec.Result;
            f.Controls.Add(b);
            if (spec.Primary && primary == null) primary = b;
            right -= w + 8;
        }
        if (buttons.Count == 0)
        {
            var b = Theme.MakeButton(Lang.T("知道了", "OK"), 92, true);
            b.Location = new Point(right - 92, btnY);
            b.DialogResult = DialogResult.OK;
            f.Controls.Add(b);
            primary = b;
        }

        f.Controls.Add(bar);
        f.Controls.Add(lbl);
        f.Controls.Add(sep);
        f.AcceptButton = primary;
        f.FormBorderStyle = FormBorderStyle.FixedDialog;
        Theme.DarkTitleBar(f);
        return f.ShowDialog(owner);
    }

    public static DialogResult Info(IWin32Window owner, string title, string body) =>
        Show(owner, title, body, new NoticeButton(Lang.T("知道了", "OK"), DialogResult.OK, true));

    public static DialogResult YesNo(IWin32Window owner, string title, string body, string? yes = null, string? no = null) =>
        Show(owner, title, body,
             new NoticeButton(no ?? Lang.T("取消", "Cancel"), DialogResult.Cancel),
             new NoticeButton(yes ?? Lang.T("确定", "OK"), DialogResult.Yes, true));
}

/// <summary>
/// 无线连接弹窗：IP 和端口分开两个框。以前是一个“IP[:端口]”框，实测用户会把冒号填错位置、
/// 或者把端口填进 IP 后面导致整串无效，分成两个框 + 默认端口 5555 就不需要懂“:”是什么意思。
/// </summary>
internal sealed class WifiPrompt
{
    public static bool Show(IWin32Window owner, string? initIp, int initPort, out string ip, out int port)
    {
        // out 参数不能在 Click  lambda 里直接写，先收到局部变量，窗口关完再交出去
        string gotIp = "";
        int gotPort = initPort;
        ip = ""; port = initPort;

        using var f = new Form
        {
            Text = Lang.T("无线连接", "Wi-Fi connection"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(440, 270),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            BackColor = Theme.WindowBack,
            ForeColor = Theme.Text,
            Font = Theme.UiFont,
            AutoScaleMode = AutoScaleMode.None,
        };

        var tip = new Label
        {
            Text = Lang.T("掌机和电脑要连同一个 Wi-Fi。下面两项分开填：", "The device and PC must be on the same Wi-Fi. Fill in both fields:"),
            AutoSize = false,
            Location = new Point(16, 14),
            Size = new Size(408, 22),
            ForeColor = Theme.Text,
            UseMnemonic = false,
        };
        var lblIp = new Label { Text = Lang.T("掌机 IP", "Device IP"), AutoSize = true, Location = new Point(16, 54), ForeColor = Theme.TextDim, UseMnemonic = false };
        var txtIp = new TextBox
        {
            Location = new Point(108, 50),
            Width = 222,
            Text = initIp ?? "",
            PlaceholderText = Lang.T("例如 192.168.1.23", "e.g. 192.168.1.23"),
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var lblPort = new Label { Text = Lang.T("端口", "Port"), AutoSize = true, Location = new Point(16, 90), ForeColor = Theme.TextDim, UseMnemonic = false };
        var txtPort = new TextBox
        {
            Location = new Point(108, 86),
            Width = 90,
            Text = initPort.ToString(),
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
        };
        var hint = new Label
        {
            Text = Lang.T("端口一般是 5555。\n其实不用手输：点「连接 → 无线连接」，程序会自己开通并找地址。",
                          "Port is usually 5555.\nNo typing needed: choose Connect → Connect over Wi-Fi and the app finds it for you."),
            AutoSize = false,
            Location = new Point(16, 122),
            Size = new Size(408, 54),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };

        var ok = Theme.MakeButton(Lang.T("连接", "Connect"), 84, true);
        ok.Location = new Point(256, 226);
        ok.DialogResult = DialogResult.None;
        var cancel = Theme.MakeButton(Lang.T("取消", "Cancel"), 84);
        cancel.Location = new Point(348, 226);
        cancel.DialogResult = DialogResult.Cancel;

        ok.Click += (_, _) =>
        {
            var raw = txtIp.Text.Trim();
            // 容忍用户又把端口写进 IP 框里：自动拆出来，而不是报错
            int colon = raw.IndexOf(':');
            if (colon > 0)
            {
                if (int.TryParse(raw[(colon + 1)..], out int cp)) { txtPort.Text = cp.ToString(); }
                raw = raw[..colon].Trim();
                txtIp.Text = raw;
            }
            var parts = raw.Split('.');
            if (parts.Length != 4 || !parts.All(x => byte.TryParse(x, out _)))
            {
                Notice.Show(f,
                    Lang.T("IP 地址不对。\n\n应该是四段数字，中间用点隔开，例如 192.168.1.23。\n（地址在掌机的「设置 → WLAN → 已连网络」里能看到）",
                           "Invalid IP address.\n\nIt should be four numbers separated by dots, e.g. 192.168.1.23.\n(Find it on the device under Settings → WLAN → current network)"),
                    Lang.T("无线连接", "Wi-Fi connection"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtIp.Focus();
                return;
            }
            if (!int.TryParse(txtPort.Text.Trim(), out int p) || p < 1 || p > 65535)
            {
                Notice.Show(f,
                    Lang.T("端口要是 1 到 65535 之间的数字，一般就是 5555。", "Port must be a number between 1 and 65535; usually 5555."),
                    Lang.T("无线连接", "Wi-Fi connection"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                txtPort.Focus();
                return;
            }
            gotIp = raw; gotPort = p;
            f.DialogResult = DialogResult.OK;
        };

        f.Controls.AddRange(new Control[] { tip, lblIp, txtIp, lblPort, txtPort, hint, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        Theme.DarkTitleBar(f);
        txtIp.Select();

        bool result = f.ShowDialog(owner) == DialogResult.OK;
        ip = gotIp; port = gotPort;
        return result;
    }
}

/// <summary>
/// 搜到多台无线掌机时的选择框。做成“点一下名字”而不是“再输数字”，因为走这条路就是为了不让用户输 IP。
/// </summary>
internal static class ServicePrompt
{
    public static AdbService? Show(IWin32Window owner, IReadOnlyList<AdbService> services)
    {
        using var f = new Form
        {
            Text = Lang.T("选择无线设备", "Select a wireless device"),
            FormBorderStyle = FormBorderStyle.FixedDialog,
            StartPosition = FormStartPosition.CenterParent,
            ClientSize = new Size(450, 318),
            MaximizeBox = false,
            MinimizeBox = false,
            ShowInTaskbar = false,
            BackColor = Theme.WindowBack,
            ForeColor = Theme.Text,
            Font = Theme.UiFont,
            AutoScaleMode = AutoScaleMode.None,
        };

        var tip = new Label
        {
            Text = Lang.T("在局域网里找到这些设备，选中后点「连接」：", "Found these devices on the local network. Select one and click Connect:"),
            AutoSize = false,
            Location = new Point(16, 12),
            Size = new Size(418, 22),
            ForeColor = Theme.Text,
            UseMnemonic = false,
        };
        var list = new ListBox
        {
            Location = new Point(16, 42),
            Size = new Size(418, 194),
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            BorderStyle = BorderStyle.FixedSingle,
            ItemHeight = 30,
            IntegralHeight = false,
        };
        foreach (var s in services) list.Items.Add(s);
        if (list.Items.Count > 0) list.SelectedIndex = 0;

        var ok = Theme.MakeButton(Lang.T("连接", "Connect"), 84, true);
        ok.Location = new Point(258, 252);
        ok.DialogResult = DialogResult.OK;
        var cancel = Theme.MakeButton(Lang.T("取消", "Cancel"), 84);
        cancel.Location = new Point(350, 252);
        cancel.DialogResult = DialogResult.Cancel;
        list.DoubleClick += (_, _) => { if (list.SelectedIndex >= 0) f.DialogResult = DialogResult.OK; };

        f.Controls.AddRange(new Control[] { tip, list, ok, cancel });
        f.AcceptButton = ok;
        f.CancelButton = cancel;
        Theme.DarkTitleBar(f);

        if (f.ShowDialog(owner) != DialogResult.OK) return null;
        return list.SelectedItem as AdbService;
    }
}

/// <summary>
/// 单项设置弹窗：从顶部菜单打开，只装对应的一组参数，改完即时生效。
/// </summary>
internal sealed class SettingsDialog : Form
{
    private readonly SettingsPanel _view;
    private readonly AppConfig _cfg;
    private readonly Action _applied;

    public SettingsDialog(AppConfig cfg, string section, Action applied)
    {
        _cfg = cfg;
        _applied = applied;

        Text = Lang.T(SectionName(section) + "设置", SectionName(section) + " settings");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.WindowBack;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(444, 460);

        _view = new SettingsPanel
        {
            Dock = DockStyle.Fill,
            Width = 444,
        };
        _view.Build(section);
        _view.LoadFrom(cfg.Current);
        _view.Changed += () =>
        {
            _view.ApplyTo(_cfg.Current);
            _applied();
        };

        // 顶部一句大白话先说清“这页管什么、改完要不要重连”，比让人猜选项强
        var hint = new Label
        {
            Text = SectionHint(section),
            AutoSize = false,
            Dock = DockStyle.Top,
            Height = 46,
            Padding = new Padding(16, 14, 16, 0),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };

        // 底部按钮条：按钮靠右，和 Notice 弹窗保持一致
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Theme.BarBack };
        var close = Theme.MakeButton(Lang.T("关闭", "Close"), 92);
        close.Location = new Point(bottom.Width - close.Width - 16, 12);
        bottom.Controls.Add(close);
        bottom.Resize += (_, _) => close.Location = new Point(bottom.ClientSize.Width - close.Width - 16, (bottom.Height - close.Height) / 2);
        close.Click += (_, _) => Close();

        // 规则：Fill 的控件必须第一个加，否则会被 Top/Bottom 挤掉（L-16）
        Controls.Add(_view);
        Controls.Add(bottom);
        Controls.Add(hint);
        Shown += (_, _) => Theme.DarkTitleBar(this);
    }

    private static string SectionName(string section) => section switch
    {
        "画面" => Lang.T("画面", "Video"),
        "声音" => Lang.T("声音", "Audio"),
        "操作" => Lang.T("操作", "Controls"),
        "显示" => Lang.T("显示", "Display"),
        "设备" => Lang.T("设备", "Device"),
        _ => section,
    };

    private static string SectionHint(string section) => section switch
    {
        "画面" => Lang.T("这几项决定掌机把画面压成什么样。改完要重新连接才生效。",
                         "These control how the device encodes the video. Changes take effect after reconnecting."),
        "声音" => Lang.T("没声音、声音断续、声音对不上口型，都在这里调（立即生效）。",
                         "No sound, crackling, or audio out of sync: adjust here (applies immediately)."),
        "操作" => Lang.T("鼠标、键盘、手柄怎么控制掌机（立即生效）。",
                         "How the mouse, keyboard and gamepad control the device (applies immediately)."),
        "显示" => Lang.T("画面看着舒不舒服，改完立即生效。",
                         "Picture look and feel; applies immediately."),
        "设备" => Lang.T("掌机自己的省电与连接习惯（立即生效）。",
                         "Device power and connection habits (applies immediately)."),
        _ => "",
    };
}
