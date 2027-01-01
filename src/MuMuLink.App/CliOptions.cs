namespace MuMuLink.App;

/// <summary>
/// 命令行开关。除了给用户用，更重要的是让"自动化自检"能在没人点鼠标的情况下驱动整个程序。
/// </summary>
public sealed class CliOptions
{
    public bool AutoConnect { get; private set; }
    public bool EnableGamepad { get; private set; }
    public bool Fullscreen { get; private set; }
    public bool Maximize { get; private set; }
    public bool DebugLog { get; private set; }
    public bool SelfTest { get; private set; }
    public string? DecoderBackend { get; private set; }
    public string? Device { get; private set; }
    /// <summary>--switch=IP：直接连接 Switch（SysDVR 网络模式），不经过安卓设备选择。</summary>
    public string? SwitchTarget { get; private set; }
    public string? Profile { get; private set; }
    /// <summary>投屏屏幕覆盖：auto（跟着亮屏走）或固定 display id（"0" 主屏 / "1" 副屏）；只本次生效，不落盘。</summary>
    public string? ScreenTarget { get; private set; }
    public int SelfTestSeconds { get; private set; } = 20;
    /// <summary>--cast：本次启动直接开启「投送到安卓设备」转播（不写入配置，测试/自动化用）。</summary>
    public bool Cast { get; private set; }
    /// <summary>--dlg=picture|other：启动后直接弹出对应设置窗（开发自检 / 截图核对用，不影响正常使用）。</summary>
    public string? Dialog { get; private set; }

    public static CliOptions Parse(string[] args)
    {
        var o = new CliOptions();
        foreach (var raw in args)
        {
            var a = raw.Trim();
            if (a.StartsWith("--")) a = a[2..];
            int eq = a.IndexOf('=');
            string key = eq < 0 ? a : a[..eq];
            string val = eq < 0 ? "" : a[(eq + 1)..];

            switch (key.ToLowerInvariant())
            {
                case "auto": o.AutoConnect = true; break;
                case "gamepad": o.EnableGamepad = true; break;
                case "fullscreen": case "fs": o.Fullscreen = true; break;
                case "max": case "maximized": o.Maximize = true; break;
                case "debug": case "verbose": o.DebugLog = true; break;
                case "selftest": o.SelfTest = true; o.AutoConnect = true; break;
                case "decoder": o.DecoderBackend = val; break;
                case "device": o.Device = val; o.AutoConnect = true; break;
                case "switch": if (val.Length > 0) { o.SwitchTarget = val; o.AutoConnect = true; } break;
                case "profile": o.Profile = val; break;
                case "screen": case "display": if (val.Length > 0) o.ScreenTarget = val; break;
                case "cast": o.Cast = true; break;
                case "dlg": case "dialog": if (val.Length > 0) o.Dialog = val.ToLowerInvariant(); break;
                case "seconds": if (int.TryParse(val, out int s)) o.SelfTestSeconds = Math.Clamp(s, 5, 600); break;
            }
        }
        return o;
    }
}
