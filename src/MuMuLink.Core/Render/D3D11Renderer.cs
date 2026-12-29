using System.Runtime.InteropServices;
using MuMuLink.Core.Media;
using MuMuLink.Core.Utils;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using Vortice.D3DCompiler;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MuMuLink.Core.Render;

/// <summary>
/// D3D11 呈现层：NV12 双纹理上传 + YUV→RGB 着色器 + flip 模型交换链。
/// 由解码线程直接调用 Render()，帧到屏幕之间不经过任何队列，延迟最低。
/// </summary>
public sealed class D3D11Renderer : IDisposable
{
    // ⚠ ShaderSource 里只能写 ASCII。中文注释会让 Vortice 的 Compiler.Compile 字节/字符长度错位，
    //   报出“undeclared identifier 'floa'”这种被啿掉一个字符的诡异错误（实测 2026-12-29）。要解释就写在 C# 这边。
    //
    // 锐化思路：只动亮度通道，不碰色度（把压缩噪点放大成彩色颗粒很难看，而“糊”主要是亮度细节丢的）。
    // 4 邻域均值当模糊底，差值乘强度加回去（unsharp mask）。只多 4 次采样，比整幅 RGB 锐化便宜一半。
    private const string ShaderSource = """
        struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        VSOut VSMain(uint id : SV_VertexID)
        {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
            o.uv = uv;
            return o;
        }

        Texture2D    yTex : register(t0);
        Texture2D   uvTex : register(t1);
        SamplerState smp  : register(s0);

        cbuffer Params : register(b0)
        {
            int   colorMode;   // 0=BT601 limited, 1=BT709 limited, 2=BT709 full
            float brightness;  // -1..1
            float contrast;    // 0..2
            float saturation;  // 0..2
            float sharpen;     // 0..1
            float texelX;      // 1 / srcWidth
            float texelY;      // 1 / srcHeight
            float pad0;
        };

        float4 PSMain(VSOut i) : SV_TARGET
        {
            float y = yTex.Sample(smp, i.uv).r;

            // Luma-only unsharp: y += amount * (y - avg(4 neighbours)).
            if (sharpen > 0.001)
            {
                float n = yTex.Sample(smp, i.uv + float2(0.0, -texelY)).r;
                float s = yTex.Sample(smp, i.uv + float2(0.0,  texelY)).r;
                float w = yTex.Sample(smp, i.uv + float2(-texelX, 0.0)).r;
                float e = yTex.Sample(smp, i.uv + float2( texelX, 0.0)).r;
                y += sharpen * (y - (n + s + w + e) * 0.25);
            }

            float2 c = uvTex.Sample(smp, i.uv).rg;
            float cb = c.x - 0.5;
            float cr = c.y - 0.5;

            float yr, k1, k2, k3, k4, k5;
            if (colorMode == 0)      { yr = y * 255.0 - 16.0; k1 = 1.164; k2 = 1.596; k3 = 0.813; k4 = 0.391; k5 = 2.018; }
            else if (colorMode == 1) { yr = y * 255.0 - 16.0; k1 = 1.164; k2 = 1.793; k3 = 0.811; k4 = 0.392; k5 = 2.112; }
            else                     { yr = y * 255.0;        k1 = 1.0;   k2 = 1.402; k3 = 0.714; k4 = 0.344; k5 = 1.772; }

            float yy = yr / 255.0;
            float r = k1 * yy + k2 * cr;
            float g = k1 * yy - k3 * cr - k4 * cb;
            float b = k1 * yy + k5 * cb;

            float3 rgb = saturate(float3(r, g, b));
            rgb = saturate((rgb - 0.5) * contrast + 0.5 + brightness);
            float luma = dot(rgb, float3(0.2126, 0.7152, 0.0722));
            rgb = saturate(lerp(luma.xxx, rgb, saturation));
            return float4(rgb, 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct ShaderParams
    {
        public int ColorMode;
        public float Brightness;
        public float Contrast;
        public float Saturation;
        public float Sharpen;
        public float TexelX;
        public float TexelY;
        public float Pad;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly IDXGISwapChain1 _swapChain;
    private readonly IntPtr _hwnd;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11Texture2D? _texY;
    private ID3D11Texture2D? _texUV;
    private ID3D11ShaderResourceView? _srvY;
    private ID3D11ShaderResourceView? _srvUV;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11Buffer _cb;
    private readonly ID3D11SamplerState _sampler;
    private int _texW, _texH;
    private int _outW, _outH;
    private long _lastVpLogTs;

    public bool VSync { get; set; }
    public bool AllowTearing { get; set; } = true;
    public int ColorMode { get; set; } = 1;
    public float Brightness { get; set; }
    public float Contrast { get; set; } = 1f;
    public float Saturation { get; set; } = 1f;
    /// <summary>亮度高频补偿 0..1。源只有 960x640，拉到 2.5K 屏上双线性放大必然发虚，靠它救观感。</summary>
    public float Sharpen { get; set; }
    /// <summary>显示模式：0=保持比例（有黑边） 1=铺满窗口（会拉伸） 2=1:1 像素（最清晰，可能超出窗口）。</summary>
    public int ScaleMode { get; set; }
    /// <summary>兼容旧接口：true=保持比例，false=铺满。</summary>
    public bool FitToWindow { get => ScaleMode == 0; set => ScaleMode = value ? 0 : 1; }

    public string AdapterName { get; }

    public D3D11Renderer(IntPtr hwnd, int width, int height)
    {
        var result = D3D11.D3D11CreateDevice(
            IntPtr.Zero,
            DriverType.Hardware,
            DeviceCreationFlags.BgraSupport,
            new[] { FeatureLevel.Level_12_1, FeatureLevel.Level_12_0, FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 },
            out ID3D11Device? device, out FeatureLevel level, out ID3D11DeviceContext? context);

        if (result.Failure || device == null || context == null)
        {
            result = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Hardware, DeviceCreationFlags.BgraSupport,
                null, out device, out level, out context);
            result.CheckError();
        }

        _device = device!;
        _context = context!;
        _hwnd = hwnd;

        using var dxgiFactory = DXGI.CreateDXGIFactory2<IDXGIFactory2>(false);
        var desc = new SwapChainDescription1(
            (uint)Math.Max(2, width), (uint)Math.Max(2, height),
            Format.R8G8B8A8_UNorm,
            stereo: false,
            bufferUsage: Usage.RenderTargetOutput,
            bufferCount: 3,
            scaling: Scaling.Stretch,
            swapEffect: SwapEffect.FlipDiscard,
            alphaMode: AlphaMode.Ignore,
            flags: AllowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None);

        _swapChain = dxgiFactory.CreateSwapChainForHwnd(_device, hwnd, desc, null, null);
        CreateRenderTarget(Math.Max(2, width), Math.Max(2, height));

        using var adapter = GetAdapter();
        AdapterName = adapter?.Description.VendorId switch
        {
            0x8086 => "Intel",
            0x10DE => "NVIDIA",
            0x1002 => "AMD",
            _ => "GPU",
        };

        // 着色器
        var vsBlob = Compiler.Compile(ShaderSource, "VSMain", "mumulink.hlsl", "vs_5_0");
        var psBlob = Compiler.Compile(ShaderSource, "PSMain", "mumulink.hlsl", "ps_5_0");
        _vs = _device.CreateVertexShader(vsBlob.Span);
        _ps = _device.CreatePixelShader(psBlob.Span);

        _cb = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<ShaderParams>(),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
            StructureByteStride = 0,
        });

        _sampler = _device.CreateSamplerState(SamplerDescription.LinearClamp);

        Logger.I($"D3D11 就绪: {AdapterName}, FeatureLevel {level}");
    }

    private IDXGIAdapter? GetAdapter()
    {
        try
        {
            using var dxgiDevice = _device.QueryInterface<IDXGIDevice>();
            return dxgiDevice.GetAdapter();
        }
        catch { return null; }
    }

    private void CreateRenderTarget(int w, int h)
    {
        _rtv?.Dispose();
        using var back = _swapChain.GetBuffer<ID3D11Texture2D>(0);
        _rtv = _device.CreateRenderTargetView(back);
        _outW = w;
        _outH = h;
    }

    /// <summary>切换“允许撕裂”（需要重建交换链缓冲，不能在创建后直接改标志位）。</summary>
    public void SetTearing(bool allow)
    {
        if (allow == AllowTearing) return;
        AllowTearing = allow;
        _rtv?.Dispose();
        _rtv = null;
        var hr = _swapChain.ResizeBuffers(3, (uint)_outW, (uint)_outH, Format.Unknown,
            allow ? SwapChainFlags.AllowTearing : SwapChainFlags.None);
        if (hr.Failure) Logger.W("切换撕裂支持失败: " + hr.Code + "（需重建窗口才能生效）");
        CreateRenderTarget(_outW, _outH);
    }

    /// <summary>当前创建交换链时用的标志位（ResizeBuffers 必须与创建时一致，否则 DXGI 直接拒绝）。</summary>
    private SwapChainFlags ChainFlags => AllowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None;

    public void Resize(int width, int height)
    {
        // 以窗口真实客户区（物理像素）为准，避免 DPI 缩放后 WinForms 逻辑尺寸与缓冲区对不上
        if (_hwnd != IntPtr.Zero && Win32Native.GetClientRect(_hwnd, out var rc) && rc.Right > 1 && rc.Bottom > 1)
        {
            width = rc.Right;
            height = rc.Bottom;
        }

        width = Math.Max(2, width);
        height = Math.Max(2, height);
        if (width == _outW && height == _outH) return;

        var oldW = _outW; var oldH = _outH;
        _rtv?.Dispose();
        _rtv = null;
        var hr = _swapChain.ResizeBuffers(3, (uint)width, (uint)height, Format.Unknown, ChainFlags);
        if (hr.Failure)
        {
            // 改尺寸失败（常见于标志位不匹配或缓冲区正忙）：保留旧尺寸，不要把视口指到缓冲区外面
            Logger.W($"交换链 ResizeBuffers 失败({hr.Code})，保持 {oldW}x{oldH}");
            CreateRenderTarget(oldW, oldH);
            return;
        }
        CreateRenderTarget(width, height);
        Logger.I($"交换链尺寸 -> {width}x{height}");
    }

    private void EnsureTextures(int w, int h)
    {
        if (w == _texW && h == _texH && _texY != null) return;

        _texY?.Dispose(); _texUV?.Dispose(); _srvY?.Dispose(); _srvUV?.Dispose();

        _texY = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8_UNorm,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
        });

        _texUV = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)(w / 2),
            Height = (uint)(h / 2),
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8G8_UNorm,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
        });

        _srvY = _device.CreateShaderResourceView(_texY);
        _srvUV = _device.CreateShaderResourceView(_texUV);
        _texW = w;
        _texH = h;
        Logger.I($"纹理已建立: {w}x{h}");
    }

    private unsafe void UploadPlane(ID3D11Texture2D tex, IntPtr src, int pitch, int height)
    {
        var mapResult = _context.Map(tex, 0, MapMode.WriteDiscard, MapFlags.None, out MappedSubresource map);
        mapResult.CheckError();
        try
        {
            byte* dst = (byte*)map.DataPointer;
            byte* s = (byte*)src;
            int rowBytes = (int)tex.Description.Width * GetBytesPerPixel(tex.Description.Format);
            for (int y = 0; y < height; y++)
            {
                Buffer.MemoryCopy(s + (long)y * pitch, dst + (long)y * map.RowPitch, rowBytes, rowBytes);
            }
        }
        finally
        {
            _context.Unmap(tex, 0);
        }
    }

    private static int GetBytesPerPixel(Format f) => f switch
    {
        Format.R8_UNorm => 1,
        Format.R8G8_UNorm => 2,
        _ => 1,
    };

    /// <summary>把一帧画到窗口并呈现。调用线程即呈现线程。</summary>
    public unsafe void Render(in RawFrame frame)
    {
        if (_rtv == null || frame.Width <= 0 || frame.Height <= 0) return;

        EnsureTextures(frame.Width, frame.Height);

        int uvH = frame.Height / 2;
        UploadPlane(_texY!, frame.Y, frame.YPitch, frame.Height);
        UploadPlane(_texUV!, frame.UV, frame.UVPitch, uvH);

        // 目标矩形：保持宽高比居中
        var (vx, vy, vw, vh) = ComputeViewport(frame.Width, frame.Height);
        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        if ((nowTs - _lastVpLogTs) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > 2000)
        {
            _lastVpLogTs = nowTs;
            Logger.D($"viewport {vx:F0},{vy:F0} {vw:F0}x{vh:F0} / 窗口 {_outW}x{_outH} 源 {frame.Width}x{frame.Height}");
        }

        _context.OMSetRenderTargets(_rtv, null);
        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 1f));
        _context.RSSetViewports(new[] { new Viewport(vx, vy, vw, vh, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_ps);
        _context.PSSetShaderResources(0, new[] { _srvY!, _srvUV! });
        _context.PSSetSamplers(0, new[] { _sampler });

        var p = new ShaderParams
        {
            ColorMode = ColorMode,
            Brightness = Brightness,
            Contrast = Contrast,
            Saturation = Saturation,
            Sharpen = Math.Clamp(Sharpen, 0f, 1f),
            TexelX = _texW > 0 ? 1f / _texW : 0f,
            TexelY = _texH > 0 ? 1f / _texH : 0f,
        };
        var mapResult = _context.Map(_cb, 0, MapMode.WriteDiscard, MapFlags.None, out MappedSubresource map);
        mapResult.CheckError();
        *(ShaderParams*)map.DataPointer = p;
        _context.Unmap(_cb, 0);
        _context.PSSetConstantBuffers(0, new[] { _cb });

        _context.Draw(3, 0);

        uint interval = VSync ? 1u : 0u;
        var presentFlags = (!VSync && AllowTearing) ? PresentFlags.AllowTearing : PresentFlags.None;
        var hr = _swapChain.Present(interval, presentFlags);
        if (hr.Failure) Logger.W("Present 失败: " + hr.Code);
    }

    private (float x, float y, float w, float h) ComputeViewport(int srcW, int srcH)
    {
        float outW = _outW, outH = _outH;

        if (ScaleMode == 1) return (0, 0, outW, outH);              // 铺满（拉伸）

        if (ScaleMode == 2)
        {
            // 1:1 像素，居中；画面比窗口大时裁到窗口大小（不缩放）
            float w = Math.Min(outW, srcW);
            float h = Math.Min(outH, srcH);
            return ((outW - w) / 2f, (outH - h) / 2f, w, h);
        }

        float srcAspect = srcW / (float)srcH;
        float outAspect = outW / outH;
        float vw, vh;
        if (srcAspect > outAspect) { vw = outW; vh = outW / srcAspect; }
        else { vh = outH; vw = outH * srcAspect; }
        return ((outW - vw) / 2f, (outH - vh) / 2f, vw, vh);
    }

    public void Dispose()
    {
        _texY?.Dispose();
        _texUV?.Dispose();
        _srvY?.Dispose();
        _srvUV?.Dispose();
        _rtv?.Dispose();
        _cb?.Dispose();
        _sampler?.Dispose();
        _vs?.Dispose();
        _ps?.Dispose();
        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
