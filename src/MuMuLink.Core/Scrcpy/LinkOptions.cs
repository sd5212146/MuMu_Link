using System.Globalization;
using System.Text;

namespace MuMuLink.Core.Scrcpy;

public enum VideoCodecName { H264, H265, AV1 }
public enum AudioCodecName { Opus, Aac, Flac, Raw }
/// <summary>output=系统输出混音(游戏声音走这条)；playback=AudioPlaybackCapture；mic=麦克风。</summary>
public enum AudioSourceName { Output, Playback, Mic }

/// <summary>
/// 一次投屏会话的参数。字段名与设备端服务的 key=value 选项一一对应，
/// 便于把"界面上的开关"直接翻译成启动命令。
/// </summary>
public sealed class LinkOptions
{
    /// <summary>必须与推送到设备的 server jar 版本一致，否则设备端会拒绝启动。</summary>
    public const string ServerVersion = "5.2";

    // ---- 视频 ----
    public VideoCodecName VideoCodec { get; set; } = VideoCodecName.H265;
    public int VideoBitRate { get; set; } = 8_000_000;      // bps
    public int MaxFps { get; set; } = 60;
    public int MaxSize { get; set; } = 0;                    // 0 = 原始分辨率
    public string? VideoEncoder { get; set; }                // 例如 c2.qcom.hevc.encoder
    public string? VideoCodecOptions { get; set; }           // key:type=value,...
    public string? Crop { get; set; }
    public float Angle { get; set; } = 0f;
    public string? CaptureOrientation { get; set; }          // 0/90/180/270/v-flip/h-flip/...

    /// <summary>关掉所有帧头（省带宽和一次内存拷贝），代价是拿不到 PTS，无法做延迟统计与音画同步。</summary>
    public bool RawStream { get; set; } = false;

    // ---- 音频 ----
    public bool AudioEnabled { get; set; } = true;
    public AudioCodecName AudioCodec { get; set; } = AudioCodecName.Opus;
    public int AudioBitRate { get; set; } = 128_000;
    public AudioSourceName AudioSource { get; set; } = AudioSourceName.Output;

    // ---- 控制 ----
    public bool ControlEnabled { get; set; } = true;

    // ---- 设备行为 ----
    public bool StayAwake { get; set; } = true;
    public bool PowerOffOnClose { get; set; } = false;
    public bool ShowTouches { get; set; } = false;
    public int DisplayId { get; set; } = 0;
    public string LogLevel { get; set; } = "warn";

    public static string CodecId(VideoCodecName c) => c switch
    {
        VideoCodecName.H264 => "h264",
        VideoCodecName.H265 => "h265",
        VideoCodecName.AV1 => "av1",
        _ => "h265",
    };

    public static string CodecId(AudioCodecName c) => c switch
    {
        AudioCodecName.Opus => "opus",
        AudioCodecName.Aac => "aac",
        AudioCodecName.Flac => "flac",
        AudioCodecName.Raw => "raw",
        _ => "opus",
    };

    /// <summary>生成设备端服务的启动参数（不含版本号）。</summary>
    public List<string> BuildServerArgs(uint scid)
    {
        var a = new List<string>
        {
            $"scid={scid:x8}",
            $"log_level={LogLevel}",
            // 我们显式关掉 dummy byte，握手偏移就没有歧义；帧头保留（延迟统计要用 PTS）
            "send_dummy_byte=false",
            "send_device_meta=true",
            "send_stream_meta=true",
            "tunnel_forward=true",
        };

        if (RawStream)
        {
            a.Add("raw_stream=true");
        }
        else
        {
            a.Add("send_frame_meta=true");
        }

        a.Add($"video_codec={CodecId(VideoCodec)}");
        a.Add($"video_bit_rate={VideoBitRate}");
        a.Add($"max_fps={MaxFps.ToString(CultureInfo.InvariantCulture)}");
        if (MaxSize > 0) a.Add($"max_size={MaxSize}");
        if (!string.IsNullOrWhiteSpace(VideoEncoder)) a.Add($"video_encoder={VideoEncoder}");
        if (!string.IsNullOrWhiteSpace(VideoCodecOptions)) a.Add($"video_codec_options={VideoCodecOptions}");
        if (!string.IsNullOrWhiteSpace(Crop)) a.Add($"crop={Crop}");
        if (Math.Abs(Angle) > 0.001f) a.Add($"angle={Angle.ToString(CultureInfo.InvariantCulture)}");
        if (!string.IsNullOrWhiteSpace(CaptureOrientation)) a.Add($"capture_orientation={CaptureOrientation}");
        if (DisplayId != 0) a.Add($"display_id={DisplayId}");

        if (!AudioEnabled) a.Add("audio=false");
        else
        {
            a.Add($"audio_codec={CodecId(AudioCodec)}");
            a.Add($"audio_bit_rate={AudioBitRate}");
            a.Add($"audio_source={AudioSource switch
            {
                AudioSourceName.Output => "output",
                AudioSourceName.Playback => "playback",
                AudioSourceName.Mic => "mic",
                _ => "output",
            }}");
        }

        if (!ControlEnabled) a.Add("control=false");
        if (StayAwake) a.Add("stay_awake=true");
        if (PowerOffOnClose) a.Add("power_off_on_close=true");
        if (ShowTouches) a.Add("show_touches=true");

        return a;
    }

    /// <summary>拼成 adb shell 里的一串参数（值里不含空格，直接空格连接即可）。</summary>
    public string BuildServerArgLine(uint scid)
    {
        var sb = new StringBuilder();
        foreach (var arg in BuildServerArgs(scid))
        {
            if (sb.Length > 0) sb.Append(' ');
            sb.Append(arg);
        }
        return sb.ToString();
    }
}
