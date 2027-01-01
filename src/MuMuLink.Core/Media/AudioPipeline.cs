using Concentus;
using MuMuLink.Core.Utils;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace MuMuLink.Core.Media;

/// <summary>
/// 声音通路：设备端送来的 OPUS 包 → 解码成 PCM → 写进环形缓冲 → WASAPI 共享模式播放。
/// 播放线程按固定周期来取数据，取不到就补静音（宁可短暂静音也不要让时钟停摆导致不同步）。
/// 关键：先攒够一段“缓冲垫”（预填充）再开始消费，让稳态缓冲停在垫的高度，
/// 这样收包线程偶发迟到/被渲染线程抢 CPU 时缓冲不会见底，消除持续 underrun（听感=卡顿/断续/机器人声）。
/// </summary>
public sealed class AudioPipeline : IDisposable
{
    private const int CapacityMs = 2000;

    private readonly object _gate = new();
    private readonly object _lifeLock = new();   // 串行化 Start/Stop（收包线程与 UI 线程可能并发调 Start）
    private float[] _ring = Array.Empty<float>();
    private int _head, _tail;                 // head=写位置 tail=读位置
    private int _sampleRate = 48000;
    private int _channels = 2;
    private int _ringFloats;

    private IOpusDecoder? _decoder;
    private WasapiOut? _out;
    private MMDevice? _device;
    private float[] _decodeBuf = Array.Empty<float>();
    private int _pendingSilenceFloats;
    private long _underruns;
    private long _trimmed;
    private bool _running;
    private int _cushionFloats;      // 预填充目标（浮点数）：攒够这么多才开始消费
    private bool _primed;            // 是否已攒够缓冲垫

    public bool Enabled { get; set; } = true;
    /// <summary>
    /// 投送转播（投到安卓电视/便携屏）旁路：解码出来的 PCM 以 16bit 小端交错格式交给订阅方（48kHz/立体声）。
    /// 在收包线程上触发，订阅方必须只做轻量入队；不订阅时零开销。
    /// </summary>
    public event Action<byte[], int>? CastTap;
    private byte[] _castTapBuf = Array.Empty<byte>();
    /// <summary>期望的播放缓冲（毫秒）。越小越跟手，但太小有爆音风险。</summary>
    public int LatencyMs { get; set; } = 25;
    /// <summary>声音整体延迟（毫秒）。画面比声音慢时给它加一点延迟对齐。</summary>
    public int DelayMs { get; set; }
    /// <summary>允许的最大积压（毫秒）。超过就丢旧音频，否则声音会越落越远。</summary>
    public int MaxBufferedMs { get; set; } = 120;
    public float Volume { get; set; } = 1f;
    public long Underruns => Interlocked.Read(ref _underruns);
    public long TrimmedFloats => Interlocked.Read(ref _trimmed);
    public int BufferedMs
    {
        get
        {
            lock (_gate)
            {
                if (_ringFloats <= 0 || !_running) return 0;
                int used = (_head - _tail + _ringFloats) % _ringFloats;
                return used * 1000 / Math.Max(1, _sampleRate * _channels);
            }
        }
    }

    private readonly record struct AudioFrame(byte[] Data, int Length, bool Config, long PtsUs);

    public void Start(int sampleRate, int channels)
    {
        lock (_lifeLock)
        {
            StopCore();

            _sampleRate = sampleRate <= 0 ? 48000 : sampleRate;
            _channels = channels <= 0 ? 2 : channels;
            _ringFloats = _sampleRate * _channels * CapacityMs / 1000;
            _ring = new float[_ringFloats];
            _head = _tail = 0;

            // 缓冲垫：比 WASAPI 周期大一档，吸收收包抖动；夹在 [40ms, MaxBufferedMs] 之间，
            // 既不会让低延迟档垫太厚增加音画延迟，也不会小到仍然频繁见底。
            int cushionMs = Math.Max(40, Math.Min(LatencyMs + 30, Math.Max(1, MaxBufferedMs)));
            _cushionFloats = cushionMs * _sampleRate / 1000 * _channels;
            if (_cushionFloats <= 0 || _cushionFloats >= _ringFloats) _cushionFloats = _ringFloats / 2;
            _primed = false;

            try { _decoder = OpusCodecFactory.CreateDecoder(_sampleRate, _channels); }
            catch (Exception e) { Logger.E("Opus 解码器创建失败", e); return; }

            // 真机踩坑（2026-12-31 闪退）：默认输出设备状态脏时（刚切换设备/声卡驱动抽风），
            // WasapiOut.Init 里的 IAudioClient.Initialize 会抛原生访问违例——这种异常 try/catch 接不住，
            // 整个进程直接死。先用只读的 IsFormatSupported 探测（不支持时 Init 只会抛可捕获的 COMException），
            // 探测失败就重取默认设备再试一次；还不行直接放弃声音（投屏不受影响）。
            if (!ProbeDevice())
            {
                Logger.W("音频输出设备不可用，本次跳过声音（画面不受影响）");
                try { _device?.Dispose(); } catch { }
                _device = null;
                _running = false;
                return;
            }

            try
            {
                _out = new WasapiOut(_device, AudioClientShareMode.Shared, false, Math.Max(5, LatencyMs));
                _out.Init(new PcmSource(this));
                _out.Play();
                _running = true;
                Logger.I($"音频通路就绪: {_sampleRate}Hz/{_channels}ch 缓冲 {LatencyMs}ms 垫 {cushionMs}ms 设备 {_device.FriendlyName}");
            }
            catch (Exception e)
            {
                Logger.E("音频输出启动失败（画面继续，不影响投屏）", e);
                try { _out?.Dispose(); } catch { }
                _out = null;
                try { _device?.Dispose(); } catch { }   // 失败时释放设备，下次 Start 从干净状态重建
                _device = null;
                _running = false;
            }
        }
    }

    /// <summary>取默认输出设备并探测共享模式是否支持当前浮点格式；失败重取一次再试。</summary>
    private bool ProbeDevice()
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (attempt > 0)
                {
                    try { _device?.Dispose(); } catch { }
                    _device = null;
                }
                var devices = new MMDeviceEnumerator();
                _device = devices.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
                devices.Dispose();
                var fmt = WaveFormat.CreateIeeeFloatWaveFormat(_sampleRate, _channels);
                if (_device.AudioClient.IsFormatSupported(AudioClientShareMode.Shared, fmt)) return true;
                Logger.W($"输出设备 {_device.FriendlyName} 不支持 {_sampleRate}Hz/{_channels}ch，重试");
            }
            catch (Exception e) { Logger.W("查询音频输出设备失败: " + e.Message); }
        }
        return false;
    }

    public void Stop()
    {
        lock (_lifeLock) StopCore();
    }

    private void StopCore()
    {
        _running = false;
        try { _out?.Stop(); } catch { }
        try { _out?.Dispose(); } catch { }
        _out = null;
        try { _device?.Dispose(); } catch { }
        _device = null;
        lock (_gate) { _head = _tail = 0; _pendingSilenceFloats = 0; _primed = false; }
    }

    /// <summary>在收包线程上调用。</summary>
    public void OnPacket(byte[] data, int length, bool config, long ptsUs)
    {
        if (!Enabled || !_running) return;
        var dec = _decoder;
        if (dec == null) return;

        if (config)
        {
            ParseOpusHead(data, length);
            return;
        }

        try
        {
            const int MaxFrame = 5760;                       // Opus 单包最大采样数
            int floats = MaxFrame * _channels;
            if (_decodeBuf.Length < floats) _decodeBuf = new float[floats];
            int perCh = dec.Decode(data.AsSpan(0, length), _decodeBuf.AsSpan(0, floats), MaxFrame);
            if (perCh <= 0) return;
            Write(_decodeBuf, perCh * _channels);
        }
        catch (Exception e)
        {
            Logger.D("Opus 解码失败: " + e.Message);
        }
    }

    private float[] _pcmBuf = Array.Empty<float>();

    /// <summary>
    /// 直接写入原始 16bit 小端 PCM（SysDVR 音频就是 48kHz/2ch 的 PCM，不经 Opus）。
    /// 在收包线程上调用。
    /// </summary>
    public void OnPcm16(byte[] data, int length, long ptsUs)
    {
        if (!Enabled || !_running) return;
        if (length <= 1) return;
        int samples = length / 2;
        if (_channels > 0) samples -= samples % _channels;
        if (samples <= 0) return;
        if (_pcmBuf.Length < samples) _pcmBuf = new float[samples];
        for (int i = 0; i < samples; i++)
            _pcmBuf[i] = (short)(data[i * 2] | (data[i * 2 + 1] << 8)) / 32768f;
        Write(_pcmBuf, samples);
    }

    /// <summary>从 OpusHead（CSD）里取采样率与声道数，尽量跟设备端一致。</summary>
    private void ParseOpusHead(byte[] data, int length)
    {
        try
        {
            int idx = IndexOf(data, length, "OpusHead"u8);
            if (idx < 0 || idx + 16 > length) return;
            int ch = data[idx + 9];
            int rate = BitConverter.ToInt32(data, idx + 12);
            if (ch is >= 1 and <= 8) _channels = ch;
            if (rate is > 0 and <= 192000) _sampleRate = rate;
            Logger.D($"OpusHead: {_sampleRate}Hz {_channels}ch");
        }
        catch { /* 保持默认 48k/2ch */ }
    }

    private static int IndexOf(byte[] hay, int len, ReadOnlySpan<byte> needle)
    {
        for (int i = 0; i + needle.Length <= len; i++)
        {
            bool ok = true;
            for (int j = 0; j < needle.Length; j++) if (hay[i + j] != needle[j]) { ok = false; break; }
            if (ok) return i;
        }
        return -1;
    }

    private void Write(float[] samples, int count)
    {
        // 转播旁路：把浮点样本转成 s16le 交给接收端（不乘 Volume，接收端自己控制音量）
        var tap = CastTap;
        if (tap != null && count > 0)
        {
            int bytes = count * 2;
            if (_castTapBuf.Length < bytes) _castTapBuf = new byte[bytes];
            for (int i = 0; i < count; i++)
            {
                int s = (int)(Math.Clamp(samples[i], -1f, 1f) * 32767f);
                _castTapBuf[i * 2] = (byte)s;
                _castTapBuf[i * 2 + 1] = (byte)(s >> 8);
            }
            try { tap(_castTapBuf, bytes); } catch { }
        }

        lock (_gate)
        {
            // 需要人为加延迟时，先塞一段静音，把整条声音往后推
            if (_pendingSilenceFloats <= 0 && DelayMs > 0)
                _pendingSilenceFloats = DelayMs * _sampleRate / 1000 * _channels;

            if (_pendingSilenceFloats > 0)
            {
                int sil = Math.Min(_pendingSilenceFloats, _ringFloats / 2);
                EnsureRoom(sil);
                for (int i = 0; i < sil; i++) { _ring[_head] = 0; _head = (_head + 1) % _ringFloats; }
                _pendingSilenceFloats -= sil;
            }

            EnsureRoom(count);
            for (int i = 0; i < count; i++)
            {
                _ring[_head] = samples[i] * Volume;
                _head = (_head + 1) % _ringFloats;
            }

            // 积压超过上限说明消费不及，直接丢掉旧音频追上去（听感上是一下短促跳变，比持续延迟好）
            int cap = Math.Max(1, MaxBufferedMs) * _sampleRate / 1000 * _channels;
            int used = (_head - _tail + _ringFloats) % _ringFloats;
            if (used > cap * 2)
            {
                int drop = used - cap;
                _tail = (_tail + drop) % _ringFloats;
                Interlocked.Add(ref _trimmed, drop);
            }
        }
    }

    /// <summary>空间不够就丢最旧的数据：宁可跳音也不要积压出越来越大的延迟。</summary>
    private void EnsureRoom(int need)
    {
        while ((_head - _tail + _ringFloats) % _ringFloats + need >= _ringFloats)
        {
            int drop = Math.Max(need, _sampleRate / 100 * _channels);
            _tail = (_tail + drop) % _ringFloats;
            Interlocked.Increment(ref _underruns);
        }
    }

    private int ReadFloats(float[] dest, int count)
    {
        int got = 0;
        lock (_gate)
        {
            // 预热期：还没攒够缓冲垫就先吐静音（不计 underrun、不动 tail），等垫子填满再开始正常消费
            if (!_primed)
            {
                int used = (_head - _tail + _ringFloats) % _ringFloats;
                if (used < _cushionFloats)
                {
                    for (int i = 0; i < count; i++) dest[i] = 0f;
                    return count;
                }
                _primed = true;
            }
            while (got < count && _tail != _head)
            {
                dest[got++] = _ring[_tail];
                _tail = (_tail + 1) % _ringFloats;
            }
            if (got < count) Interlocked.Increment(ref _underruns);
        }
        while (got < count) dest[got++] = 0f;   // 补静音
        return count;
    }

    /// <summary>给 WasapiOut 喂数据的浮点 PCM 源。</summary>
    private sealed class PcmSource : IWaveProvider
    {
        private readonly AudioPipeline _p;
        private float[] _tmp = Array.Empty<float>();

        public PcmSource(AudioPipeline p)
        {
            _p = p;
            WaveFormat = WaveFormat.CreateIeeeFloatWaveFormat(p._sampleRate, p._channels);
        }

        public WaveFormat WaveFormat { get; }

        public int Read(byte[] buffer, int offset, int count)
        {
            int floats = count / 4;
            if (_tmp.Length < floats) _tmp = new float[floats];
            _p.ReadFloats(_tmp, floats);
            Buffer.BlockCopy(_tmp, 0, buffer, offset, count);
            return count;
        }
    }

    public void Dispose() => Stop();
}
