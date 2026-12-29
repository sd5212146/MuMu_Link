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
    public string? Profile { get; private set; }
    public int SelfTestSeconds { get; private set; } = 20;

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
                case "profile": o.Profile = val; break;
                case "seconds": if (int.TryParse(val, out int s)) o.SelfTestSeconds = Math.Clamp(s, 5, 600); break;
            }
        }
        return o;
    }
}
