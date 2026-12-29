namespace MuMuLink.Core.Media;

/// <summary>解码后的一帧（NV12）。指针仅在回调期间有效，渲染端要么当场上传要么复制。</summary>
public readonly struct RawFrame
{
    public IntPtr Y { get; init; }
    public IntPtr UV { get; init; }
    public int YPitch { get; init; }
    public int UVPitch { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    /// <summary>设备侧采集时间戳（微秒），用于端到端延迟估算。</summary>
    public long PtsUs { get; init; }
    /// <summary>本机收到该帧包的时间戳（Stopwatch 单位）。</summary>
    public long RecvTimestamp { get; init; }
    /// <summary>解码完成的本机时间戳（Stopwatch 单位）。</summary>
    public long DecodeDoneTimestamp { get; init; }
}

public interface IVideoDecoder : IDisposable
{
    /// <summary>在解码线程上触发。</summary>
    event Action<RawFrame>? FrameReady;

    /// <summary>送入一个编码包。buffer 仅在调用期间有效。</summary>
    void Decode(ReadOnlySpan<byte> data, long ptsUs, bool config, bool keyFrame, long recvTimestamp);

    /// <summary>会话尺寸变化（编码器重启/分辨率变化）。</summary>
    void NotifySize(int width, int height);

    /// <summary>因跟不上而丢包时触发，用于统计。</summary>
    event Action? PacketDropped;

    string BackendName { get; }
}
