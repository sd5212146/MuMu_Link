using System.Text.Json;
using System.Text.Json.Serialization;
using MuMuLink.Core.Scrcpy;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Config;

/// <summary>一套可调参数。既作为全局默认，也作为"每个游戏一份"的模板。</summary>
public sealed class LinkProfile
{
    public string Name { get; set; } = "默认";

    // 视频
    public VideoCodecName VideoCodec { get; set; } = VideoCodecName.H265;
    public int VideoBitRate { get; set; } = 10_000_000;
    public int MaxFps { get; set; } = 60;
    public int MaxSize { get; set; }
    public string? VideoEncoder { get; set; }
    public string? VideoCodecOptions { get; set; }
    public string? Crop { get; set; }
    public float Angle { get; set; }
    public string? CaptureOrientation { get; set; }

    // 音频
    public bool AudioEnabled { get; set; } = true;
    public AudioCodecName AudioCodec { get; set; } = AudioCodecName.Opus;
    public int AudioBitRate { get; set; } = 128_000;
    public AudioSourceName AudioSource { get; set; } = AudioSourceName.Output;
    public int AudioLatencyMs { get; set; } = 25;
    public int AudioDelayMs { get; set; }
    public int AudioMaxBufferMs { get; set; } = 120;
    public float Volume { get; set; } = 1f;

    // 呈现
    public bool VSync { get; set; }
    public bool AllowTearing { get; set; } = true;
    public int ColorMode { get; set; } = 1;      // 0=601有限 1=709有限 2=709全范围
    public float Brightness { get; set; }
    public float Contrast { get; set; } = 1f;
    public float Saturation { get; set; } = 1f;
    /// <summary>锐化强度 0..1。掌机原生就是 640x960，拉到 2K/4K 屏上必须靠算法补高频才不发虚。</summary>
    public float Sharpen { get; set; } = 0.35f;
    /// <summary>超分辨率（FSR 1.0：EASU 边缘自适应放大 + RCAS 锐化）：源帧比窗口小时先把画面放大再显示，代替普通双线性拉伸。默认关，「一键设置→画质优先」会打开。</summary>
    public bool FsrEnabled { get; set; }
    /// <summary>超分锐化强度 0..1（RCAS，独立于 Sharpen）：映射成 stops = 2×值，默认 0.2 ≈ 0.4。</summary>
    public float FsrSharpness { get; set; } = 0.2f;
    /// <summary>0=保持比例（黑边） 1=铺满窗口（拉伸） 2=1:1 像素。</summary>
    public int ScaleMode { get; set; }

    // 输入
    public bool ControlEnabled { get; set; } = true;
    public bool GamepadEnabled { get; set; }
    public int GamepadIndex { get; set; }
    public float DeadZoneScale { get; set; } = 1f;
    public bool MouseAsTouch { get; set; } = true;
    public bool ShowTouches { get; set; }

    // 设备行为
    public bool StayAwake { get; set; } = true;
    public bool PowerOffOnClose { get; set; }
    public bool RawStream { get; set; }

    public LinkOptions ToOptions() => new()
    {
        VideoCodec = VideoCodec,
        VideoBitRate = VideoBitRate,
        MaxFps = MaxFps,
        MaxSize = MaxSize,
        VideoEncoder = VideoEncoder,
        VideoCodecOptions = VideoCodecOptions,
        Crop = Crop,
        Angle = Angle,
        CaptureOrientation = CaptureOrientation,
        AudioEnabled = AudioEnabled,
        AudioCodec = AudioCodec,
        AudioBitRate = AudioBitRate,
        AudioSource = AudioSource,
        ControlEnabled = ControlEnabled,
        StayAwake = StayAwake,
        PowerOffOnClose = PowerOffOnClose,
        ShowTouches = ShowTouches,
        RawStream = RawStream,
    };

    public static LinkProfile FromOptions(LinkOptions o) => new()
    {
        VideoCodec = o.VideoCodec,
        VideoBitRate = o.VideoBitRate,
        MaxFps = o.MaxFps,
        MaxSize = o.MaxSize,
        VideoEncoder = o.VideoEncoder,
        VideoCodecOptions = o.VideoCodecOptions,
        Crop = o.Crop,
        Angle = o.Angle,
        CaptureOrientation = o.CaptureOrientation,
        AudioEnabled = o.AudioEnabled,
        AudioCodec = o.AudioCodec,
        AudioBitRate = o.AudioBitRate,
        AudioSource = o.AudioSource,
        ControlEnabled = o.ControlEnabled,
        StayAwake = o.StayAwake,
        PowerOffOnClose = o.PowerOffOnClose,
        ShowTouches = o.ShowTouches,
        RawStream = o.RawStream,
    };
}

/// <summary>一个游戏（前台应用包名）绑定一套参数。</summary>
public sealed class GameBinding
{
    public string Package { get; set; } = "";
    public string ProfileName { get; set; } = "默认";
}

public sealed class AppConfig
{
    /// <summary>当前配置：默认使用「极限低延迟」（速度优先）；一键设置画质优先/速度优先会再切。</summary>
    public LinkProfile Current { get; set; } = PresetFactory.LowLatency();
    public List<LinkProfile> Profiles { get; set; } = new();
    public List<GameBinding> Bindings { get; set; } = new();

    public bool AutoConnect { get; set; }
    public bool AutoReconnect { get; set; } = true;
    public bool Hud { get; set; } = true;
    /// <summary>HUD 位置：0=左上 1=右上 2=左下 3=右下（默认右上角）。</summary>
    public int HudCorner { get; set; } = 1;
    /// <summary>横竖屏切换时自动把窗口宽度调成与画面同比例。</summary>
    public bool AutoFitWindow { get; set; } = true;
    /// <summary>连接后自动熄灭掌机屏幕（默认打开）。可在「画面 → 熄灭掌机屏幕」切换。</summary>
    public bool ScreenOffOnConnect { get; set; } = true;
    /// <summary>投送到安卓设备（局域网转播）：开启后电脑监听 TCP 27184 / UDP 27185，安卓电视/便携屏上的
    /// MuMuLink 接收端 App 能自动发现并观看当前投屏画面和声音。默认关（不主动开端口）。</summary>
    public bool CastRelayEnabled { get; set; }

    // 帧生成（补帧）：在电脑上生成中间帧（默认：关闭；帧混合方案 + 目标 60 帧 / 最高 2x）
    /// <summary>是否开启帧生成（默认关；「一键设置→画质优先」会打开）。补帧跑在 PC 的 D3D11 上，掌机只负责跑游戏和编码。</summary>
    public bool LsfgEnabled { get; set; }
    /// <summary>Lossless.dll 路径（用户自备，不随程序分发）。留空时自动在程序目录和 DEV\tools\lsfg 里找。</summary>
    public string? LsfgDllPath { get; set; }
    /// <summary>每个源帧生成几张中间帧：1=2x，2=3x，3=4x（目标帧率为 0 时直接按倍率输出）。默认 2x：最省显卡、适配常见 60Hz 屏。</summary>
    public int LsfgGeneratedFrames { get; set; } = 1;
    /// <summary>补帧目标帧率上限：0=无上限（按倍率），60/90/120=尽量补到这个帧率就不再往上补。默认 60（多数屏幕 60Hz）。</summary>
    public int LsfgTargetFps { get; set; } = 60;
    /// <summary>补帧方案："lossless"=小黄鸭（执行用户自备的 Lossless.dll）/ "blend"=帧混合（前后两帧淡入淡出，不算运动）/ "builtin"=内置光流补帧（不用任何 DLL）。默认 blend：不依赖外部文件、零额外延迟、永不破面，风险最低。</summary>
    public string LsfgMode { get; set; } = "blend";
    /// <summary>旧版本的默认方案是「内置光流」（用户大多没主动选过）：一次性把它换成新的默认「帧混合」，只跑一次，之后用户自己选的不再插手。</summary>
    public bool LsfgBlendMigrated { get; set; }
    /// <summary>内置补帧的光流精度（仅「内置」方案有效）：4=标准（一个运动矢量管原画面 4x4 像素，省显卡），2=精细（2x2，马赛克格子更细，约多花 6 倍计算）。默认 2（精细，最高画质）。</summary>
    public int LsfgFlowScale { get; set; } = 2;
    /// <summary>小黄鸭补帧档位（仅「小黄鸭」方案有效）：true=performance（廉价着色器 + 中间图减半，更省显卡、补帧新增延迟更低），false=quality。默认画质档（最高画质）。</summary>
    public bool LsfgPerformance { get; set; } = false;
    /// <summary>投屏哪块屏幕："auto"=跟着亮屏的那块走（折叠屏合盖投外屏、展开投内屏）；也可固定写 display id（"0" 主屏 / "1" 副屏）。</summary>
    public string ScreenTarget { get; set; } = "auto";
    public bool FullscreenOnConnect { get; set; }
    public string? LastDeviceSerial { get; set; }
    /// <summary>WiFi 连接上次填的地址，IP 和端口分开存（混在一个框里小白会写成 1.2.3.4:5555 然后填错位置）。</summary>
    public string? WifiIp { get; set; }
    public int WifiPort { get; set; } = 5555;
    /// <summary>Switch（SysDVR）上次连的 IP，下次打开连接窗口时自动填上。</summary>
    public string? SwitchIp { get; set; }
    public string? AdbPath { get; set; }
    public string? ServerJarPath { get; set; }
    public string? FfmpegPath { get; set; }
    public string? DecoderBackend { get; set; }     // auto | avcodec | ffmpeg | mf
    public bool DebugLog { get; set; }
    public int WindowWidth { get; set; } = 1180;
    public int WindowHeight { get; set; } = 760;
    /// <summary>界面语言："zh"（中文）或 "en"（English）。在「关于 → 语言」切换。</summary>
    public string Language { get; set; } = "zh";

    // 键盘当手柄（关于 → 高级设置 → 按键设置）
    /// <summary>是否把电脑键盘当手柄用。</summary>
    public bool KeyGamepadEnabled { get; set; }
    /// <summary>手柄键位布局："xbox"（A 在下）或 "switch"（A 在右、B 在下）。</summary>
    public string GamepadLayout { get; set; } = "xbox";
    /// <summary>键盘当手柄的键位表：手柄键名 -> 电脑按键名（Keys 枚举名）；值为空串表示该键未绑定。</summary>
    public Dictionary<string, string> KeyGamepadMap { get; set; } = new();

    // 掌机输出分辨率：首次改分辨率前记下掌机出厂密度覆盖值，用于「恢复原始」
    /// <summary>记录基线密度覆盖值的设备序列号。</summary>
    public string? ResBaseSerial { get; set; }
    /// <summary>掌机出厂时的密度覆盖值（wm density 的 Override density），0 表示出厂没有覆盖。</summary>
    public int ResBaseDensityOverride { get; set; }

    [JsonIgnore]
    public static string FilePath { get; } = Path.Combine(AppPaths.DataDir, "config.json");

    public static AppConfig Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var cfg = JsonSerializer.Deserialize<AppConfig>(File.ReadAllText(FilePath));
                if (cfg != null)
                {
                    cfg.Migrate();
                    Logger.D("已载入配置: " + FilePath);
                    return cfg;
                }
            }
        }
        catch (Exception e) { Logger.W("配置文件读取失败，使用默认值: " + e.Message); }

        var def = new AppConfig();
        def.SeedDefaults();
        return def;
    }

    /// <summary>造一份出厂默认配置（含内置预设），供「恢复初始设置」使用。</summary>
    public static AppConfig CreateDefault()
    {
        var def = new AppConfig();
        def.SeedDefaults();
        return def;
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(AppPaths.DataDir);
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e) { Logger.W("配置保存失败: " + e.Message); }
    }

    /// <summary>补上内置预设，并保证 Current 一定存在。</summary>
    private void Migrate()
    {
        if (Profiles.Count == 0) SeedDefaults();
        foreach (var p in PresetFactory.BuiltIn())
            if (Profiles.All(x => x.Name != p.Name)) Profiles.Add(p);
        // 补帧默认档迁移：老配置里停留在旧默认值「内置光流」的改推「帧混合」（不依赖 DLL、永不破面）
        if (!LsfgBlendMigrated)
        {
            LsfgBlendMigrated = true;
            if (LsfgMode == "builtin") { LsfgMode = "blend"; Save(); }
        }
    }

    private void SeedDefaults() => Profiles.AddRange(PresetFactory.BuiltIn());

    public LinkProfile GetProfile(string name) =>
        Profiles.FirstOrDefault(p => p.Name == name) ?? Current;

    /// <summary>按前台应用找绑定的预设，没有就用当前。</summary>
    public LinkProfile ResolveForApp(string? foregroundPackage)
    {
        if (!string.IsNullOrEmpty(foregroundPackage))
        {
            var b = Bindings.FirstOrDefault(x =>
                x.Package.Equals(foregroundPackage, StringComparison.OrdinalIgnoreCase));
            if (b != null) return GetProfile(b.ProfileName);
        }
        return Current;
    }
}

/// <summary>内置档位。数值按"960x640@60 + USB3 带宽充裕"来定。</summary>
public static class PresetFactory
{
    /// <summary>速度优先（默认）：低码率、低音频缓冲，不补帧不开超分。</summary>
    public static LinkProfile LowLatency() => new()
    {
        Name = "极限低延迟",
        VideoCodec = VideoCodecName.H265, VideoBitRate = 6_000_000, MaxFps = 60,
        AudioLatencyMs = 15, AudioMaxBufferMs = 80, VSync = false,
        FsrEnabled = false,
    };

    public static IEnumerable<LinkProfile> BuiltIn()
    {
        yield return LowLatency();
        yield return new LinkProfile
        {
            Name = "平衡",
            VideoCodec = VideoCodecName.H265, VideoBitRate = 10_000_000, MaxFps = 60,
            AudioLatencyMs = 25, AudioMaxBufferMs = 120, VSync = false,
        };
        yield return new LinkProfile
        {
            Name = "高清",
            VideoCodec = VideoCodecName.H265, VideoBitRate = 20_000_000, MaxFps = 60,
            AudioLatencyMs = 40, AudioMaxBufferMs = 250, VSync = false,
            FsrEnabled = true,
        };
        yield return new LinkProfile
        {
            Name = "省带宽",
            VideoCodec = VideoCodecName.H265, VideoBitRate = 3_000_000, MaxFps = 30, MaxSize = 720,
            AudioBitRate = 96_000, AudioLatencyMs = 40, VSync = false,
        };
    }
}
