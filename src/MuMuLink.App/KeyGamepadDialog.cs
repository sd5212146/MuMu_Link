using MuMuLink.Core.Config;
using MuMuLink.Core.Input;

namespace MuMuLink.App;

/// <summary>键盘当手柄的配置读写：把手柄键名 + 按键名（Keys 枚举名）换算成运行时用的虚拟键码表。</summary>
internal static class KeyGamepadConfig
{
    /// <summary>合并默认键位和用户保存的键位（空串 = 用户主动清除，不再回落到默认）。</summary>
    public static Dictionary<string, int> Resolve(AppConfig cfg)
    {
        var map = KeyGamepadMap.Defaults();
        if (cfg.KeyGamepadMap != null && cfg.KeyGamepadMap.Count > 0)
        {
            foreach (var kv in cfg.KeyGamepadMap)
            {
                if (!map.ContainsKey(kv.Key)) continue;
                if (string.IsNullOrEmpty(kv.Value)) { map.Remove(kv.Key); continue; }
                if (Enum.TryParse<Keys>(kv.Value, out var k)) map[kv.Key] = (int)k;
            }
        }
        return map;
    }

    /// <summary>把当前键位表存进配置（未绑定的写空串，避免下次读回默认值）。</summary>
    public static void Save(AppConfig cfg, Dictionary<string, int> map)
    {
        var saved = new Dictionary<string, string>();
        foreach (var btn in KeyGamepadMap.Buttons)
            saved[btn] = map.TryGetValue(btn, out int vk) ? ((Keys)vk).ToString() : "";
        cfg.KeyGamepadMap = saved;
    }

    /// <summary>程序自己的快捷键，键位表里不允许占用（否则全屏退出、连接等会被手柄键吃掉）。</summary>
    public static bool IsReserved(Keys k) =>
        k is Keys.F1 or Keys.F2 or Keys.F3 or Keys.F5 or Keys.F9 or Keys.F11 or Keys.Escape;

    public static string KeyName(Keys k) => k switch
    {
        Keys.D0 => "0", Keys.D1 => "1", Keys.D2 => "2", Keys.D3 => "3", Keys.D4 => "4",
        Keys.D5 => "5", Keys.D6 => "6", Keys.D7 => "7", Keys.D8 => "8", Keys.D9 => "9",
        Keys.Up => "↑", Keys.Down => "↓", Keys.Left => "←", Keys.Right => "→",
        Keys.OemMinus => "-", Keys.Oemplus => "=",
        Keys.OemOpenBrackets => "[", Keys.OemCloseBrackets => "]",
        Keys.OemPipe => "\\", Keys.OemSemicolon => ";", Keys.OemQuotes => "'",
        Keys.Oemcomma => ",", Keys.OemPeriod => ".", Keys.OemQuestion => "/", Keys.Oemtilde => "`",
        Keys.Back => "Backspace",
        Keys.Escape => "Esc",
        Keys.Enter => "Enter",
        Keys.Space => "Space",
        Keys.Tab => "Tab",
        _ => k.ToString(),
    };
}

/// <summary>
/// 按键设置弹窗：把电脑键盘当手柄用（给每个手柄键绑一个键盘按键），支持 Xbox / Switch 两种键位布局。
/// 虚拟手柄仍是通用 Xbox360 HID 设备（最稳）；Switch 布局只改变 A/B、X/Y 对应的 HID 位置与键名显示。
/// </summary>
internal sealed class KeyGamepadDialog : Form
{
    private const int PadX = 18;
    private const int RowW = 504;

    private readonly AppConfig _cfg;
    private readonly Action _applied;
    private readonly Dictionary<string, int> _map;
    private readonly Dictionary<string, Label> _nameLabels = new();
    private readonly Dictionary<string, Label> _keyFields = new();
    private readonly Dictionary<string, Button> _clearButtons = new();

    private CheckBox _enable = null!;
    private Button _btnXbox = null!, _btnSwitch = null!;
    private Label _status = null!;
    private string? _capturing;
    private bool _loading;

    public KeyGamepadDialog(AppConfig cfg, Action applied)
    {
        _cfg = cfg;
        _applied = applied;
        _map = KeyGamepadConfig.Resolve(cfg);
        if (_cfg.GamepadLayout != KeyGamepadMap.LayoutSwitch) _cfg.GamepadLayout = KeyGamepadMap.LayoutXbox;

        Text = Lang.T("按键设置", "Key mapping");
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterParent;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = Theme.WindowBack;
        ForeColor = Theme.Text;
        Font = Theme.UiFont;
        AutoScaleMode = AutoScaleMode.None;
        ClientSize = new Size(560, 620);
        KeyPreview = true;
        // 捕获键位时不要让系统输入法截走按键（否则按 J 只会收到 ProcessKey）
        ImeMode = ImeMode.Disable;

        // 顶部：说明 + 开关 + 布局选择
        var top = new Panel { Dock = DockStyle.Top, Height = 138, BackColor = Theme.WindowBack };
        var hint = new Label
        {
            Text = Lang.T(
                "给手柄的每个键绑一个电脑键盘按键：点右边的键位框，再按键盘上想绑的键（按 Esc 取消）。改完立即生效，连接掌机后按这些键就等于按手柄。\n" +
                "Xbox 布局：A 在下、B 在右、X 在左、Y 在上；Switch 布局：A 在右、B 在下、X 在上、Y 在左。",
                "Bind a PC keyboard key to each gamepad button: click the key box on the right, then press the key (Esc cancels). Changes apply immediately; while connected these keys act as gamepad buttons.\n" +
                "Xbox layout: A bottom, B right, X left, Y top. Switch layout: A right, B bottom, X top, Y left."),
            AutoSize = false,
            Location = new Point(PadX, 10),
            Size = new Size(524, 54),
            ForeColor = Theme.TextDim,
            UseMnemonic = false,
        };
        _enable = new CheckBox
        {
            Text = Lang.T("把电脑键盘当手柄（连接掌机后生效）", "Use the PC keyboard as a gamepad (while connected)"),
            AutoSize = true,
            Checked = _cfg.KeyGamepadEnabled,
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            Location = new Point(PadX, 70),
            UseMnemonic = false,
        };
        var layoutLbl = new Label
        {
            Text = Lang.T("手柄布局", "Layout"),
            AutoSize = true,
            Location = new Point(PadX, 102),
            ForeColor = Theme.Text,
            UseMnemonic = false,
        };
        _btnXbox = Theme.MakeButton(Lang.T("Xbox 布局（A 在下）", "Xbox layout (A bottom)"), 196);
        _btnXbox.Location = new Point(88, 96);
        _btnXbox.Size = new Size(210, 30);
        _btnSwitch = Theme.MakeButton(Lang.T("Switch 布局（A 在右）", "Switch layout (A right)"), 196);
        _btnSwitch.Location = new Point(304, 96);
        _btnSwitch.Size = new Size(210, 30);
        var topLine = new Panel { Dock = DockStyle.Bottom, Height = 1, BackColor = Theme.Line };
        top.Controls.AddRange(new Control[] { hint, _enable, layoutLbl, _btnXbox, _btnSwitch, topLine });

        // 底部按钮条
        var bottom = new Panel { Dock = DockStyle.Bottom, Height = 54, BackColor = Theme.BarBack };
        _status = new Label
        {
            AutoSize = false,
            Location = new Point(PadX, 8),
            Size = new Size(320, 38),
            ForeColor = Theme.TextDim,
            TextAlign = ContentAlignment.MiddleLeft,
            UseMnemonic = false,
        };
        var restore = Theme.MakeButton(Lang.T("恢复默认", "Reset defaults"), 104);
        restore.Location = new Point(340, 12);
        var close = Theme.MakeButton(Lang.T("关闭", "Close"), 92, true);
        close.Location = new Point(452, 12);
        bottom.Controls.AddRange(new Control[] { _status, restore, close });
        bottom.Resize += (_, _) =>
        {
            close.Location = new Point(bottom.ClientSize.Width - close.Width - 16, (bottom.Height - close.Height) / 2);
            restore.Location = new Point(close.Left - restore.Width - 8, (bottom.Height - restore.Height) / 2);
        };

        // 中间：可滚动的键位表
        var flow = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoScroll = true,
            BackColor = Theme.PanelBack,
            Padding = new Padding(12, 8, 8, 8),
        };
        foreach (var id in KeyGamepadMap.Buttons) flow.Controls.Add(BuildRow(id));
        Theme.EnableDarkScrollbars(flow);

        // 规则：Fill 的控件必须第一个加（L-16）
        Controls.Add(flow);
        Controls.Add(bottom);
        Controls.Add(top);
        Shown += (_, _) => Theme.DarkTitleBar(this);
        Deactivate += (_, _) => { if (_capturing != null) { _capturing = null; UpdateFields(); } };

        _loading = true;
        _enable.CheckedChanged += (_, _) =>
        {
            if (_loading) return;
            _cfg.KeyGamepadEnabled = _enable.Checked;
            _applied();
            SetStatus(_enable.Checked
                ? Lang.T("已开启：连接掌机后按这些键等于按手柄。", "On: while connected these keys act as gamepad buttons.")
                : Lang.T("已关闭键盘当手柄。", "Keyboard as gamepad is off."));
        };
        _btnXbox.Click += (_, _) => SetLayout(KeyGamepadMap.LayoutXbox);
        _btnSwitch.Click += (_, _) => SetLayout(KeyGamepadMap.LayoutSwitch);
        restore.Click += (_, _) => RestoreDefaults();
        close.Click += (_, _) => Close();
        _loading = false;

        UpdateLayoutButtons();
        UpdateFields();
    }

    private Panel BuildRow(string id)
    {
        var row = new Panel
        {
            Width = RowW,
            Height = 34,
            Margin = new Padding(0, 1, 0, 1),
            BackColor = Color.Transparent,
        };
        var name = new Label
        {
            AutoSize = false,
            Location = new Point(4, 8),
            Size = new Size(190, 20),
            ForeColor = Theme.Text,
            BackColor = Color.Transparent,
            UseMnemonic = false,
        };
        var key = new Label
        {
            TextAlign = ContentAlignment.MiddleCenter,
            Location = new Point(196, 4),
            Size = new Size(180, 26),
            BackColor = Theme.ControlBack,
            ForeColor = Theme.Text,
            Font = Theme.Mono,
            Cursor = Cursors.Hand,
            UseMnemonic = false,
        };
        key.Click += (_, _) => StartCapture(id);
        key.Paint += (_, e) =>
        {
            bool cap = _capturing == id;
            using var pen = new Pen(cap ? Theme.Accent : Theme.Line);
            e.Graphics.DrawRectangle(pen, 0, 0, key.Width - 1, key.Height - 1);
        };
        var clear = Theme.MakeButton(Lang.T("清除", "Clear"), 62);
        clear.Size = new Size(62, 26);
        clear.Location = new Point(388, 4);
        clear.Click += (_, _) => ClearBinding(id);

        row.Controls.AddRange(new Control[] { name, key, clear });
        _nameLabels[id] = name;
        _keyFields[id] = key;
        _clearButtons[id] = clear;
        return row;
    }

    private string ButtonLabel(string id)
    {
        bool sw = _cfg.GamepadLayout == KeyGamepadMap.LayoutSwitch;
        return id switch
        {
            "LB" => sw ? "L" : "LB",
            "RB" => sw ? "R" : "RB",
            "LT" => sw ? "ZL" : "LT",
            "RT" => sw ? "ZR" : "RT",
            "Back" => sw ? Lang.T("Minus（−）", "Minus (-)") : "Back",
            "Start" => sw ? Lang.T("Plus（+）", "Plus (+)") : "Start",
            "Guide" => sw ? Lang.T("Home 键", "Home") : "Guide",
            "DpadUp" => Lang.T("十字键 ↑", "D-Pad Up"),
            "DpadDown" => Lang.T("十字键 ↓", "D-Pad Down"),
            "DpadLeft" => Lang.T("十字键 ←", "D-Pad Left"),
            "DpadRight" => Lang.T("十字键 →", "D-Pad Right"),
            _ => id,
        };
    }

    private void UpdateLayoutButtons()
    {
        bool sw = _cfg.GamepadLayout == KeyGamepadMap.LayoutSwitch;
        StyleToggle(_btnXbox, !sw);
        StyleToggle(_btnSwitch, sw);
    }

    private static void StyleToggle(Button b, bool on)
    {
        b.BackColor = on ? Theme.AccentStrong : Theme.ControlBack;
        b.ForeColor = on ? Color.White : Theme.Text;
        b.FlatAppearance.BorderColor = on ? Theme.Accent : Theme.Line;
        b.FlatAppearance.MouseOverBackColor = on ? Theme.Accent : Theme.ControlHover;
    }

    private void UpdateFields()
    {
        foreach (var id in KeyGamepadMap.Buttons)
        {
            if (!_nameLabels.TryGetValue(id, out var name) || !_keyFields.TryGetValue(id, out var key)) continue;
            name.Text = ButtonLabel(id);
            bool bound = _map.TryGetValue(id, out int vk);
            bool cap = _capturing == id;
            key.Text = cap ? Lang.T("按键盘上的键…", "Press a key…")
                           : bound ? KeyGamepadConfig.KeyName((Keys)vk) : Lang.T("未设置", "Not set");
            key.ForeColor = cap ? Theme.Accent : bound ? Theme.Text : Theme.TextDim;
            key.Invalidate();
            if (_clearButtons.TryGetValue(id, out var clear)) clear.Enabled = bound;
        }
    }

    private void StartCapture(string id)
    {
        _capturing = id;
        SetStatus(Lang.T("请按键盘上想绑的键；按 Esc 取消。", "Press the key to bind; Esc cancels."));
        UpdateFields();
    }

    private void SetStatus(string text) { if (!IsDisposed) _status.Text = text; }

    private void SetLayout(string layout)
    {
        if (_cfg.GamepadLayout == layout) return;
        _cfg.GamepadLayout = layout;
        _capturing = null;
        _applied();
        UpdateLayoutButtons();
        UpdateFields();
        SetStatus(layout == KeyGamepadMap.LayoutSwitch
            ? Lang.T("已切换为 Switch 布局：A 在右、B 在下。", "Switched to Switch layout: A right, B bottom.")
            : Lang.T("已切换为 Xbox 布局：A 在下、B 在右。", "Switched to Xbox layout: A bottom, B right."));
    }

    private void ClearBinding(string id)
    {
        if (_capturing == id) _capturing = null;
        if (!_map.Remove(id)) { UpdateFields(); return; }
        KeyGamepadConfig.Save(_cfg, _map);
        _applied();
        UpdateFields();
        SetStatus(Lang.F("已清除「{0}」的绑定。", "Cleared \"{0}\".", ButtonLabel(id)));
    }

    private void RestoreDefaults()
    {
        _capturing = null;
        _map.Clear();
        foreach (var kv in KeyGamepadMap.Defaults()) _map[kv.Key] = kv.Value;
        KeyGamepadConfig.Save(_cfg, _map);
        _applied();
        UpdateFields();
        SetStatus(Lang.T("已恢复默认键位。", "Defaults restored."));
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (_capturing != null)
        {
            e.Handled = true;
            e.SuppressKeyPress = true;
            var k = e.KeyCode;
            if (k == Keys.Escape)
            {
                _capturing = null;
                UpdateFields();
                SetStatus(Lang.T("已取消。", "Cancelled."));
                return;
            }
            if (k is Keys.None or Keys.ProcessKey or Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin)
            {
                SetStatus(Lang.T("这个键是修饰键，请按一个普通按键。", "That is a modifier key; press a regular key."));
                return;
            }
            if (KeyGamepadConfig.IsReserved(k))
            {
                SetStatus(Lang.T("F1/F2/F3/F5/F9/F11 是程序快捷键，请换一个键。", "F1/F2/F3/F5/F9/F11 are app shortcuts; pick another key."));
                return;
            }
            string id = _capturing;
            _capturing = null;
            string? conflict = null;
            foreach (var kv in _map)
                if (kv.Value == (int)k && kv.Key != id) { conflict = kv.Key; break; }
            if (conflict != null) _map.Remove(conflict);
            _map[id] = (int)k;
            KeyGamepadConfig.Save(_cfg, _map);
            _applied();
            UpdateFields();
            SetStatus(conflict == null
                ? Lang.F("已把「{0}」设为 {1}。", "Set \"{0}\" to {1}.", ButtonLabel(id), KeyGamepadConfig.KeyName(k))
                : Lang.F("已把「{0}」设为 {1}；「{2}」原来也是这个键，已清空。", "Set \"{0}\" to {1}; \"{2}\" used this key and was cleared.", ButtonLabel(id), KeyGamepadConfig.KeyName(k), ButtonLabel(conflict)));
            return;
        }
        base.OnKeyDown(e);
    }
}
