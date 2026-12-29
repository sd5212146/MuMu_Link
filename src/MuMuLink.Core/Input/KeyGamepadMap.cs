namespace MuMuLink.Core.Input;

/// <summary>
/// 键盘当手柄的逻辑键位目录与默认键位（Windows 虚拟键码，不依赖 WinForms）。
/// 逻辑键名与布局无关；实际发出的 HID 按键位由布局决定：
/// Xbox 布局 A 在下（South）、B 在右（East）、X 在左（West）、Y 在上（North）；
/// Switch 布局按任天堂位置对应：A 在右（East）、B 在下（South）、X 在上（North）、Y 在左（West）。
/// </summary>
public static class KeyGamepadMap
{
    public const string LayoutXbox = "xbox";
    public const string LayoutSwitch = "switch";

    /// <summary>键位表里允许出现的逻辑键名（顺序即界面展示顺序）。</summary>
    public static readonly string[] Buttons =
    {
        "A", "B", "X", "Y",
        "LB", "RB", "LT", "RT",
        "Back", "Start", "L3", "R3", "Guide",
        "DpadUp", "DpadDown", "DpadLeft", "DpadRight",
    };

    /// <summary>
    /// 默认键位：U/I/J/K 排成 2×2 对应 X/Y/A/B 的位置，Q/E 肩键，1/2 扳机，
    /// Tab/Enter 对应 Back/Start，方向键 = 十字键；避开程序快捷键 F1/F2/F3/F5/F9/F11 与 Esc。
    /// </summary>
    public static Dictionary<string, int> Defaults() => new()
    {
        ["A"] = 'J', ["B"] = 'K', ["X"] = 'U', ["Y"] = 'I',
        ["LB"] = 'Q', ["RB"] = 'E', ["LT"] = '1', ["RT"] = '2',
        ["Back"] = 9,    // Tab
        ["Start"] = 13,  // Enter
        ["L3"] = 'Z', ["R3"] = 'C', ["Guide"] = 'G',
        ["DpadUp"] = 0x26, ["DpadDown"] = 0x28, ["DpadLeft"] = 0x25, ["DpadRight"] = 0x27,
    };
}
