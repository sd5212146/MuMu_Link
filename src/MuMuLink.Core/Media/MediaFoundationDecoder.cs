using System.Collections.Concurrent;
using System.Diagnostics;
using MuMuLink.Core.Utils;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.MediaFoundation;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MuMuLink.Core.Media;

/// <summary>
/// 系统硬件解码后端（MediaFoundation MFT）。
///
/// 两条输出路径，构造时自动探测：
///  1) 系统内存路径：MFT 直接给内存里的 NV12（IMF2DBuffer.Lock2D），不需要显卡设备；
///  2) 显卡路径：MFT 要求绑定 DXGI device manager（多数核显/独显的硬解器都这样），
///     输出是显存纹理 → 在"本解码器私有"的 D3D11 设备上 CopyResource 到 staging 纹理再 Map 回读。
///
/// 私有设备 = 解码线程独占，渲染线程用自己的设备，避免两个线程抢同一个 immediate context。
/// 任何一步失败都抛异常，由 LinkSession 自动回落 ffmpeg。
/// </summary>
public sealed class MediaFoundationDecoder : IVideoDecoder
{
    /// <summary>调试开关：MUMULINK_MF_SYSMEM=1 时不去绑显卡设备（把 D3D 排除掉方便定位问题）。</summary>
    private static readonly int SysmemOnly =
        Environment.GetEnvironmentVariable("MUMULINK_MF_SYSMEM") == "1" ? 1 : 0;

    /// <summary>IID_ID3D11Texture2D（D3D11 头文件常量，Vortice 没公开）。</summary>
    private static readonly Guid IidD3D11Texture2D = new("085F458C-4CBA-4DB3-BE97-B6A1FB13F27C");

    /// <summary>MFStartup 每进程只需一次（0=未启动 1=已启动 2=启动失败）。</summary>
    private static int _mfState;

    private readonly IMFTransform _mft;
    private int _inId;
    private int _outId;
    private bool _gpuMode;

    // 仅显卡路径使用
    private ID3D11Device? _device;
    private ID3D11DeviceContext? _ctx;
    private IMFDXGIDeviceManager? _dxgiManager;
    private ID3D11Texture2D? _staging;
    private int _stageW, _stageH;

    private readonly ConcurrentQueue<long> _recvQueue = new();
    private int _width, _height;
    private int _stride;
    private long _frames, _inputFails;
    private int _dbgOut;
    /// <summary>MFT 要求客户端预分配输出样本（MFT_OUTPUT_STREAM_INFO_FLAG_REQUIRED）。</summary>
    private bool _clientAlloc;
    private int _outSampleSize;
    private bool _dead;

    public string BackendName => _gpuMode ? "mf-gpu" : "mf-sysmem";
    public event Action<RawFrame>? FrameReady;
    public event Action? PacketDropped;

    /// <summary>诊断用：实际承担解码的 MFT 名称（如 "Intel(R) Hardware HEVC Decoder"）。</summary>
    public string FriendlyName { get; private set; } = "";

    public MediaFoundationDecoder(string codecName, int width, int height)
    {
        if (width <= 0 || height <= 0) throw new ArgumentException("解码尺寸非法");
        _width = width;
        _height = height;

        EnsureStartup();

        Guid subType = codecName switch
        {
            "h264" => VideoFormatGuids.H264,
            "av1" => VideoFormatGuids.Vp90,   // 目前没有 AV1 硬解 MFT 时会走到失败分支，回落 ffmpeg
            _ => VideoFormatGuids.Hevc,
        };

        // 先试硬件 MFT，再试软件/本机 MFT（Windows 的 HEVC 扩展属于后者）
        _mft = OpenTransform(subType, width, height, hardware: true)
               ?? OpenTransform(subType, width, height, hardware: false)
               ?? throw new NotSupportedException("没找到可用的 MediaFoundation 视频解码器");

        Logger.I($"MF 解码器就绪: {(string.IsNullOrEmpty(FriendlyName) ? codecName : FriendlyName)} " +
                 $"模式={BackendName} in={_inId} out={_outId} stride={_stride}");
    }

    private static void EnsureStartup()
    {
        if (Interlocked.CompareExchange(ref _mfState, 1, 0) == 0)
        {
            try
            {
                var r = MediaFactory.MFStartup(false);
                if (r.Failure) throw new NotSupportedException("MFStartup 失败: 0x" + r.Code.ToString("X8"));
            }
            catch
            {
                Volatile.Write(ref _mfState, 2);
                throw;
            }
        }
        else if (Volatile.Read(ref _mfState) == 2)
        {
            throw new NotSupportedException("MediaFoundation 之前启动失败");
        }
    }

    // ---------------- 建立解码器 ----------------

    private IMFTransform? OpenTransform(Guid subType, int w, int h, bool hardware)
    {
        var flags = hardware
            ? EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter
            : EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagLocalmft | EnumFlag.EnumFlagSortandfilter;

        IMFActivateCollection? acts;
        try { acts = MediaFactory.MFTEnumEx(TransformCategoryGuids.VideoDecoder, (uint)flags, null, null); }
        catch (Exception e) { Logger.D($"MFTEnumEx({(hardware ? "hw" : "sw")}) 失败: " + e.Message); return null; }
        if (acts == null) return null;

        int idx = 0;
        foreach (var act in acts)
        {
            if (idx++ >= 6) break;   // 试够就行，别把每个 MFT 都激活一遍
            IMFTransform? t = null;
            try
            {
                t = act.ActivateObject<IMFTransform>();
                if (t == null) continue;

                string name = "";
                try { name = act.GetAllocatedString(TransformAttributeKeys.MftFriendlyNameAttribute) ?? ""; } catch { }

                if (!Configure(t, subType, w, h, out bool gpu, out _inId, out _outId, out _stride,
                               ref _device, ref _ctx, ref _dxgiManager))
                {
                    t.Dispose();
                    ReleaseDxgi(ref _device, ref _ctx, ref _dxgiManager);
                    continue;
                }

                _gpuMode = gpu;
                FriendlyName = name;
                return t;
            }
            catch (Exception e)
            {
                Logger.D($"候选 MFT #{idx} 不可用: {e.Message}");
                try { t?.Dispose(); } catch { }
                ReleaseDxgi(ref _device, ref _ctx, ref _dxgiManager);
            }
        }
        return null;
    }

    private bool Configure(IMFTransform t, Guid subType, int w, int h,
                                  out bool gpuMode, out int inId, out int outId, out int stride,
                                  ref ID3D11Device? device, ref ID3D11DeviceContext? ctx,
                                  ref IMFDXGIDeviceManager? mgr)
    {
        gpuMode = false;
        inId = 0;
        outId = 1;
        stride = w;

        try
        {
            t.GetStreamCount(out int pcIn, out int pcOut);
            if (pcIn != 1 || pcOut != 1) return false;
            try
            {
                // 复杂 MFT 才实现 GetStreamIDs；单入单出的直接报 MF_E_INVALIDREQUEST，用约定编号
                int[] ii = new int[pcIn], oo = new int[pcOut];
                t.GetStreamIDs(pcIn, ii, pcOut, oo);
                inId = ii[0];
                outId = oo[0];
            }
            catch { inId = 0; outId = 1; }
        }
        catch { return false; }

        // MF_LOW_LATENCY（mfidl.h）：部分解码 MFT 认这个提示，会减少内部攒帧
        try
        {
            t.Attributes.Set(new Guid("9EADE66A-5B5B-48A4-9B03-DE9E1D581880"), true);
            Logger.D("MF 已设 MF_LOW_LATENCY");
        }
        catch (Exception e) { Logger.D("设 MF_LOW_LATENCY 失败: " + e.Message.Split('\n')[0]); }
        // 路径一：挂上显卡设备再协商类型（硬解器基本都要求）
        if (SysmemOnly == 0 && TryAttachDxgi(t, ref device, ref ctx, ref mgr) && TrySetTypes(t, subType, w, h, inId, outId, out stride, out inId, out outId))
        {
            gpuMode = true;
            return true;
        }
        ReleaseDxgi(ref device, ref ctx, ref mgr);

        // 路径二：不挂设备，直接要系统内存 NV12
        if (TrySetTypes(t, subType, w, h, inId, outId, out stride, out inId, out outId))
        {
            gpuMode = false;
            return true;
        }
        return false;
    }

    private static bool TryAttachDxgi(IMFTransform t, ref ID3D11Device? device,
                                      ref ID3D11DeviceContext? ctx, ref IMFDXGIDeviceManager? mgr)
    {
        try
        {
            var res = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware,
                DeviceCreationFlags.BgraSupport,
                new[] { FeatureLevel.Level_12_1, FeatureLevel.Level_12_0, FeatureLevel.Level_11_0 },
                out ID3D11Device? d, out _, out ID3D11DeviceContext? c);
            if (res.Failure || d == null || c == null) return false;
            device = d;
            ctx = c;

            mgr = MediaFactory.MFCreateDXGIDeviceManager();
            mgr.ResetDevice(device).CheckError();

            // 参数是 device manager 的 COM 指针
            t.ProcessMessage(TMessageType.MessageSetD3DManager, new UIntPtr((ulong)(long)mgr.NativePointer));

            // 输出纹理带 Decode|ShaderResource 绑定（为以后零拷贝上屏留口子）
            try
            {
                var a = t.Attributes;
                a.Set(TransformAttributeKeys.D3D11Aware, true).CheckError();
                a.Set(TransformAttributeKeys.D3D11Bindflags,
                      (uint)(Vortice.Direct3D11.BindFlags.Decoder | Vortice.Direct3D11.BindFlags.ShaderResource));
                a.Set(TransformAttributeKeys.D3D11Usage, (uint)ResourceUsage.Default);
            }
            catch (Exception e) { Logger.D("设置 D3D11 绑定属性失败（不影响解码）: " + e.Message); }
            return true;
        }
        catch (Exception e)
        {
            Logger.D("绑定显卡设备失败: " + e.Message);
            ReleaseDxgi(ref device, ref ctx, ref mgr);
            return false;
        }
    }

    private static void ReleaseDxgi(ref ID3D11Device? device, ref ID3D11DeviceContext? ctx,
                                    ref IMFDXGIDeviceManager? mgr)
    {
        try { mgr?.Dispose(); } catch { }
        try { ctx?.Dispose(); } catch { }
        try { device?.Dispose(); } catch { }
        mgr = null; ctx = null; device = null;
    }

    private bool TrySetTypes(IMFTransform t, Guid subType, int w, int h,
                                    int inId, int outId, out int stride, out int usedIn, out int usedOut)
    {
        stride = w;
        usedIn = inId;
        usedOut = outId;
        string last = "";
        try
        {
            // 输入：拿 MFT 自己列出来的类型当模板（它最清楚需要哪些属性），只改分辨率。
            // 手推 media type 会让大多数 MFT 报 MF_E_INVALIDMEDIATYPE。
            IMFMediaType? inTmpl = PickTemplate(t, inId, subType, w, h, input: true);
            if (inTmpl == null)
            {
                inTmpl = MediaFactory.MFCreateMediaType();
                inTmpl.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
                inTmpl.Set(MediaTypeAttributeKeys.Subtype, subType).CheckError();
                MediaFactory.MFSetAttributeSize(inTmpl, MediaTypeAttributeKeys.FrameSize, (uint)w, (uint)h).CheckError();
            }
            else
            {
                // 模板里可能带着 0x0 的尺寸；先用模板原样试，不行再带尺寸重试
                Logger.D("MF 拿到输入模板，目标尺寸 " + w + "x" + h);
            }
            try { inTmpl.Set(MediaTypeAttributeKeys.AvgBitrate, 20_000_000u); } catch { }
    
            bool inOk = false;
            foreach (int id in new[] { inId, 0 })
            {
                try { t.SetInputType(id, inTmpl, 0); usedIn = id; inOk = true; break; }
                catch (Exception e) { last = $"SetInputType({id}): {e.Message.Split('\n')[0]}"; Logger.D("MF " + last); }
            }
            if (!inOk)
            {
                Logger.D("MF 输入类型设置失败: " + last);
                return false;
            }
    
            // 输出：必须在设完输入类型之后枚举（大多数解码器才是这样的顺序）
            bool outOk = false;
            var outTmpl = PickTemplate(t, outId, VideoFormatGuids.NV12, w, h, input: false);
            if (outTmpl != null)
            {
                foreach (int id in new[] { outId, 1, 0 })
                {
                    try { t.SetOutputType(id, outTmpl, 0); usedOut = id; outOk = true; break; }
                    catch (Exception e) { last = $"SetOutputType({id},模板): {e.Message.Split('\n')[0]}"; Logger.D("MF " + last); }
                }
            }
            if (!outOk)
            {
                foreach (int id in new[] { outId, 1, 0 })
                {
                    try { t.SetOutputType(id, MakeNv12Type(w, h), 0); usedOut = id; outOk = true; break; }
                    catch (Exception e) { last = $"SetOutputType({id},自建): {e.Message.Split('\n')[0]}"; Logger.D("MF " + last); }
                }
            }
            if (!outOk)
            {
                Logger.D("MF 输出类型设置失败: " + last);
                return false;
            }
    
            var cur = t.GetOutputCurrentType(usedOut);
            uint cw = (uint)w, ch = (uint)h;
            try { MediaFactory.MFGetAttributeSize(cur, MediaTypeAttributeKeys.FrameSize, out cw, out ch); } catch { }
            stride = (int)MediaFactory.MFGetAttributeUInt32(cur, MediaTypeAttributeKeys.DefaultStride, (uint)w);
            Logger.D($"MF 类型 OK: in={usedIn} out={usedOut} {cw}x{ch} stride={stride}");
            foreach (int id in new[] { usedOut })
            {
                try
                {
                    var osi = t.GetOutputStreamInfo(id);
                    // MFT_OUTPUT_STREAM_INFO_FLAG_REQUIRED = 0x1 → 客户端必须递样本进来，否则 ProcessOutput 直接 E_INVALIDARG
                    _clientAlloc = (osi.Flags & 0x1) != 0;
                    _outSampleSize = Math.Max(osi.Size, w * h * 3 / 2);
                    Logger.D($"MF 输出流 id={id} flags={osi.Flags} size={osi.Size} align={osi.Alignment} 客户端预分配={_clientAlloc} 用={_outSampleSize}");
                }
                catch (Exception e) { Logger.D($"MF 输出流 id={id} 查询失败({e.Message.Split('\n')[0]})"); }
            }
            foreach (int id in new[] { 0, 1 })
            {
                try { var isi = t.GetInputStreamInfo(id); Logger.D($"MF 输入流 id={id} flags={isi.Flags} size={isi.Size} align={isi.Alignment}"); }
                catch { }
            }
    
            try { t.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero); } catch (Exception e) { Logger.D("BeginStreaming: " + e.Message); }
            try { t.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero); } catch (Exception e) { Logger.D("StartOfStream: " + e.Message); }
            return true;
        }
        catch (Exception e)
        {
            Logger.D($"MFT 类型协商失败(sub={subType:N}): {e.Message}");
            return false;
        }
    }

    /// <summary>从 MFT 提供的类型列表里挑出子类型匹配的一个，并把尺寸改成目标尺寸。</summary>
    private static IMFMediaType? PickTemplate(IMFTransform t, int streamId, Guid want, int w, int h, bool input)
    {
        // 单入单出 MFT 的输出流编号到底是 0 还是 1 各家不一，两个都试
        int[] ids = streamId == 0 ? new[] { 0, 1 } : new[] { streamId, 0 };
        foreach (int id in ids)
        {
            for (int i = 0; i < 16; i++)
            {
                IMFMediaType mt;
                try { mt = input ? t.GetInputAvailableType(id, i) : t.GetOutputAvailableType(id, i); }
                catch { break; }
                try
                {
                    Guid sub = mt.GetGUID(MediaTypeAttributeKeys.Subtype);
                    if (sub != want) continue;
                }
                catch { continue; }
                try { MediaFactory.MFSetAttributeSize(mt, MediaTypeAttributeKeys.FrameSize, (uint)w, (uint)h); } catch { }
                return mt;
            }
        }
        return null;
    }

    private static IMFMediaType MakeNv12Type(int w, int h)
    {
        var outType = MediaFactory.MFCreateMediaType();
        outType.Set(MediaTypeAttributeKeys.MajorType, MediaTypeGuids.Video).CheckError();
        outType.Set(MediaTypeAttributeKeys.Subtype, VideoFormatGuids.NV12).CheckError();
        MediaFactory.MFSetAttributeSize(outType, MediaTypeAttributeKeys.FrameSize, (uint)w, (uint)h).CheckError();
        try { MediaFactory.MFSetAttributeRatio(outType, MediaTypeAttributeKeys.FrameRate, 60, 1); } catch { }
        try { outType.Set(MediaTypeAttributeKeys.InterlaceMode, 0u); } catch { }      // Progressive
        try { outType.Set(MediaTypeAttributeKeys.FixedSizeSamples, true); } catch { }
        try { outType.Set(MediaTypeAttributeKeys.SampleSize, (uint)(w * h * 3 / 2)); } catch { }
        try { outType.Set(MediaTypeAttributeKeys.DefaultStride, (uint)w); } catch { }
        return outType;
    }

    // ---------------- 喂包 / 取帧 ----------------

    /// <summary>上层在尺寸变化时会直接重建解码器，这里只同步记账字段。</summary>
    public void NotifySize(int width, int height)
    {
        _width = width;
        _height = height;
    }

    public void Decode(ReadOnlySpan<byte> data, long ptsUs, bool config, bool keyFrame, long recvTimestamp)
    {
        if (_dead || data.Length == 0) return;

        if (!config) _recvQueue.Enqueue(recvTimestamp);
        else if (_recvQueue.Count > 16) _recvQueue.Clear();   // CSD 出现 = 新 GOP，丢掉过期时间戳

        try
        {
            // 输出端满了 MFT 会拒绝收包，先把已完成的帧取走
            if (_mft.GetInputStatus(_inId) < 0) Drain();
            if (_inputFails == 0 && _frames < 3) Logger.D($"MF feed #{_frames + _recvQueue.Count}: in={_inId} len={data.Length}");

            using var mem = MediaFactory.MFCreateMemoryBuffer(data.Length);
            unsafe
            {
                mem.Lock(out IntPtr dst, out int maxLen, out int curLen);
                try
                {
                    fixed (byte* src = data)
                        System.Buffer.MemoryCopy((void*)src, (void*)dst, maxLen, Math.Min(data.Length, maxLen));
                }
                finally { mem.Unlock(); }
            }
            mem.CurrentLength = data.Length;

            var sample = MediaFactory.MFCreateSample();
            try
            {
                sample.AddBuffer(mem);
                if (ptsUs > 0) sample.SampleTime = ptsUs * 10;       // MF 的时间单位是 100ns
                sample.SampleDuration = 166_667;                     // 60fps，给 MFT 一个帧长参考
                _mft.ProcessInput(_inId, sample, 0);
                if (_frames < 3) Logger.D($"MF ProcessInput ok (in={_inId})");
            }
            finally { sample.Dispose(); }

            Drain();
        }
        catch (Exception e)
        {
            if (++_inputFails == 1 || _inputFails % 120 == 0)
                Logger.W($"MF ProcessInput 失败(累计 {_inputFails}): {e.Message}");
            if (_inputFails > 600)
            {
                _dead = true;
                Logger.E("MF 解码连续失败过多，停掉本后端（画面会停在最后一帧）");
            }
            else PacketDropped?.Invoke();
        }
    }

    /// <summary>把 MFT 流水线里剩的帧取出来（自检工具用；正常投屏时靠后续包自然带出）。</summary>
    public void Flush() { for (int k = 0; k < 16; k++) Drain(); }

    private void Drain()
    {
        for (int guard = 0; guard < 8; guard++)
        {
            // 要求客户端预分配时：每次新建一个样本（引用计数交给 marshaling，避免我们提前释放）
            IMFSample? provided = null;
            if (_clientAlloc)
            {
                provided = MediaFactory.MFCreateSample();
                provided.AddBuffer(MediaFactory.MFCreateMemoryBuffer(_outSampleSize));
            }
            var odb = new OutputDataBuffer { StreamID = _outId, Sample = provided!, Status = 0, Events = null! };
            var hr = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb, out var poutStatus);
            if (_dbgOut < 6)
            {
                _dbgOut++;
                Logger.D($"MF ProcessOutput -> 0x{hr.Code:X8} status={poutStatus} sample={(odb.Sample == null ? "null" : "ok")} inQ={_recvQueue.Count}");
            }
            if (hr.Failure || odb.Sample == null)
            {
                // E_INVALIDARG 常见原因：输出流编号不是 SetOutputType 成功的那个，换一个试
                if (hr.Code == unchecked((int)0x80070057) && _dbgOut < 8)
                {
                    int alt = _outId == 0 ? 1 : 0;
                    var odb2 = new OutputDataBuffer { StreamID = alt, Sample = null!, Status = 0, Events = null! };
                    var hr2 = _mft.ProcessOutput(ProcessOutputFlags.None, 1, ref odb2, out _);
                    Logger.D($"MF ProcessOutput 换输出流号 {alt} -> 0x{hr2.Code:X8} sample={(odb2.Sample == null ? "null" : "ok")}");
                    if (!hr2.Failure)
                    {
                        Logger.I($"MF 采用输出流编号 {alt}");
                        _outId = alt;
                        if (odb2.Sample != null) { using var s2 = odb2.Sample; try { Emit(s2); } catch { } }
                        continue;
                    }
                }
                break;
            }
            using var sample = odb.Sample;
            try { Emit(sample); }
            catch (Exception e)
            {
                if (_frames++ == 0) Logger.W("MF 取帧失败: " + e.Message);
            }
            finally { if (provided != null && !ReferenceEquals(provided, odb.Sample)) { try { provided.Dispose(); } catch { } } }
        }
    }

    private unsafe void Emit(IMFSample sample)
    {
        var handler = FrameReady;
        long recv = _recvQueue.TryDequeue(out var r) ? r : Stopwatch.GetTimestamp();
        if (handler == null) return;

        int w = _width, h = _height;

        if (_gpuMode)
        {
            IMFMediaBuffer? mb = null;
            IMFDXGIBuffer? dxgi = null;
            ID3D11Texture2D? tex = null;
            try
            {
                mb = sample.GetBufferByIndex(0);
                dxgi = mb.QueryInterfaceOrNull<IMFDXGIBuffer>();
                if (dxgi == null) { mb = sample.ConvertToContiguousBuffer(); }

                if (dxgi != null && _ctx != null && _device != null)
                {
                    IntPtr res = dxgi.GetResource(IidD3D11Texture2D);
                    if (res == IntPtr.Zero) throw new InvalidOperationException("GetResource 返回空纹理");
                    tex = new ID3D11Texture2D(res);
                    int tw = (int)tex.Description.Width, th = (int)tex.Description.Height;
                    EnsureStaging(tw, th);

                    _ctx.CopyResource(_staging!, tex);
                    _ctx.Map(_staging!, 0, MapMode.Read, MapFlags.None, out var map);
                    try
                    {
                        int pitch = (int)map.RowPitch;
                        handler(new RawFrame
                        {
                            Y = map.DataPointer,
                            UV = new IntPtr((long)map.DataPointer + (long)pitch * h),
                            YPitch = pitch,
                            UVPitch = pitch,
                            Width = Math.Min(w, tw),
                            Height = Math.Min(h, th),
                            PtsUs = SampleTimeUs(sample),
                            RecvTimestamp = recv,
                            DecodeDoneTimestamp = Stopwatch.GetTimestamp(),
                        });
                        _frames++;
                    }
                    finally { _ctx.Unmap(_staging!, 0); }
                }
                else
                {
                    // 显卡模式却拿不到纹理：说明这个 MFT 其实给的是内存缓冲
                    EmitFromMemory(sample, handler, recv, w, h);
                }
            }
            finally
            {
                try { tex?.Dispose(); } catch { }
                try { dxgi?.Dispose(); } catch { }
                try { mb?.Dispose(); } catch { }
            }
            return;
        }

        EmitFromMemory(sample, handler, recv, w, h);
    }

    private static void EmitFromMemory(IMFSample sample, Action<RawFrame> handler, long recv, int w, int h)
    {
        long pts = SampleTimeUs(sample);
        using var mb = sample.ConvertToContiguousBuffer();
        var b2 = mb.QueryInterfaceOrNull<IMF2DBuffer>();
        if (b2 != null)
        {
            try
            {
                b2.Lock2D(out IntPtr p, out int pitch);
                try
                {
                    if (pitch <= 0) pitch = w;
                    EmitPlane(handler, p, pitch, w, h, pts, recv);
                }
                finally { b2.Unlock2D(); }
            }
            finally { b2.Dispose(); }
            return;
        }

        mb.Lock(out IntPtr ptr, out int maxLen, out int curLen);
        try { EmitPlane(handler, ptr, w, w, h, pts, recv); }
        finally { mb.Unlock(); }
    }

    private static void EmitPlane(Action<RawFrame> handler, IntPtr y, int pitch, int w, int h, long ptsUs, long recv)
    {
        handler(new RawFrame
        {
            Y = y,
            UV = new IntPtr((long)y + (long)pitch * h),
            YPitch = pitch,
            UVPitch = pitch,
            Width = w,
            Height = h,
            PtsUs = ptsUs,
            RecvTimestamp = recv,
            DecodeDoneTimestamp = Stopwatch.GetTimestamp(),
        });
    }

    private static long SampleTimeUs(IMFSample s)
    {
        try { return s.SampleTime / 10; } catch { return 0; }   // 100ns -> us
    }

    private void EnsureStaging(int w, int h)
    {
        if (_staging != null && _stageW == w && _stageH == h) return;
        try { _staging?.Dispose(); } catch { }
        _staging = _device!.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Vortice.DXGI.Format.NV12,
            SampleDescription = Vortice.DXGI.SampleDescription.Default,
            Usage = ResourceUsage.Staging,
            BindFlags = Vortice.Direct3D11.BindFlags.None,
            CPUAccessFlags = CpuAccessFlags.Read,
            MiscFlags = ResourceOptionFlags.None,
        });
        _stageW = w;
        _stageH = h;
        Logger.D($"MF 回读纹理: {w}x{h}");
    }

    public void Dispose()
    {
        try { _mft.Dispose(); } catch { }
        try { _staging?.Dispose(); } catch { }
        ReleaseDxgi(ref _device, ref _ctx, ref _dxgiManager);
    }
}
