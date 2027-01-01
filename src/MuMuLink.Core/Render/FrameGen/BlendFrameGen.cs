using System.Runtime.InteropServices;
using MuMuLink.Core.Utils;
using Vortice.D3DCompiler;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MuMuLink.Core.Render.FrameGen;

/// <summary>
/// 帧混合补帧（方案 C）：不做运动估计，直接把上一帧与当前帧按时间比例叠起来当中间帧。
///
/// 与另外两档的取舍：
/// - <see cref="BuiltInFrameGen"/>（内置光流）：先算物体怎么动再搬运像素，边缘最实、无重影，
///   但算错运动（遮挡、硬切、纯色大面积平移）时会出破面；
/// - <see cref="LsfgGenerator"/>（小黄鸭）：机器学习光流，质量最好但要用户自备 Lossless.dll；
/// - 本类（帧混合）：像素不动，只在两个位置各留一份半透明残影 —— 所以**永远不会算错运动**、
///   开销几乎为零（每帧一次全屏绘制）、也不引入额外延迟，代价是快动作必然有重影。
///
/// 动画/漫画式内容（大量平移背景、赛璐璐上色、硬切换镜头）下，光流一旦估错就是刺眼的撕裂，
/// 而帧混合只是柔和的拖影，观感反而更耐看 —— 所以留成一档可选，并作为安卓接收端的默认。
/// </summary>
public sealed class BlendFrameGen : IFrameGenerator
{
    // ⚠ 只能写 ASCII：中文注释会让 Vortice 的 Compiler.Compile 长度错位（见 D3D11Renderer 的同类坑）
    private const string ShaderSource = """
        struct CB { float T; float3 Pad; };
        cbuffer Cb : register(b0) { CB cb; };

        struct VSOut { float4 pos : SV_POSITION; float2 uv : TEXCOORD0; };
        VSOut VSMain(uint id : SV_VertexID)
        {
            VSOut o;
            float2 uv = float2((id << 1) & 2, id & 2);
            o.pos = float4(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0, 0.0, 1.0);
            o.uv = uv;
            return o;
        }

        Texture2D<float4> tPrev : register(t0);
        Texture2D<float4> tCur  : register(t1);
        SamplerState smp : register(s0);
        float4 PSMain(VSOut i) : SV_TARGET
        {
            float3 a = tPrev.Sample(smp, i.uv).rgb;
            float3 b = tCur.Sample(smp, i.uv).rgb;
            return float4(lerp(a, b, cb.T), 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct Cb
    {
        public float T;
        public float P1, P2, P3;
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly int _w, _h, _generatedFrames;
    private readonly ID3D11VertexShader _vs;
    private readonly ID3D11PixelShader _ps;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer[] _cbs;
    private readonly ID3D11Buffer[] _cbArr = new ID3D11Buffer[1];
    private readonly ID3D11Texture2D _prev;
    private readonly ID3D11ShaderResourceView _prevSrv;
    private readonly ID3D11Texture2D[] _mid;
    private readonly ID3D11RenderTargetView[] _midRtv;
    private ID3D11Texture2D? _curFrame;
    private ID3D11ShaderResourceView? _curSrv;
    private long _fidx;

    public int Width => _w;
    public int Height => _h;
    public int GeneratedFrames => _generatedFrames;
    public bool HistoryReady => _fidx >= 2;

    public BlendFrameGen(ID3D11Device device, ID3D11DeviceContext context, int width, int height, int generatedFrames)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(context);
        if (width < 16 || height < 16)
            throw new ArgumentException($"分辨率 {width}x{height} 太小，不支持补帧");

        _device = device;
        _context = context;
        _w = width;
        _h = height;
        _generatedFrames = Math.Clamp(generatedFrames, 1, 3);

        var vsBlob = Compiler.Compile(ShaderSource, "VSMain", "mumulink_blend.hlsl", "vs_5_0");
        var psBlob = Compiler.Compile(ShaderSource, "PSMain", "mumulink_blend.hlsl", "ps_5_0");
        _vs = device.CreateVertexShader(vsBlob.Span);
        _ps = device.CreatePixelShader(psBlob.Span);
        _sampler = device.CreateSamplerState(SamplerDescription.LinearClamp);

        // 每张中间帧的混合比例固定（1 张 = 0.5，2 张 = 0.33/0.67，3 张 = 0.25/0.5/0.75），
        // 所以常量缓冲在构造时写一次就够，跑帧时不再 Map。
        _cbs = new ID3D11Buffer[_generatedFrames];
        for (int i = 0; i < _generatedFrames; i++)
        {
            var buf = device.CreateBuffer(new BufferDescription
            {
                ByteWidth = (uint)Marshal.SizeOf<Cb>(),
                Usage = ResourceUsage.Dynamic,
                BindFlags = BindFlags.ConstantBuffer,
                CPUAccessFlags = CpuAccessFlags.Write,
                MiscFlags = ResourceOptionFlags.None,
                StructureByteStride = 0,
            });
            var data = new Cb { T = (i + 1f) / (_generatedFrames + 1f) };
            context.Map(buf, 0, MapMode.Write, MapFlags.None, out MappedSubresource map);
            Marshal.StructureToPtr(data, map.DataPointer, false);
            context.Unmap(buf, 0);
            _cbs[i] = buf;
        }

        _prev = NewTexture(width, height);
        _prevSrv = device.CreateShaderResourceView(_prev);
        _mid = new ID3D11Texture2D[_generatedFrames];
        _midRtv = new ID3D11RenderTargetView[_generatedFrames];
        for (int i = 0; i < _generatedFrames; i++)
        {
            _mid[i] = NewTexture(width, height);
            _midRtv[i] = device.CreateRenderTargetView(_mid[i]);
        }

        Logger.I($"帧混合补帧就绪: {width}x{height} x{_generatedFrames + 1}（不算运动，零额外延迟）");
    }

    private ID3D11Texture2D NewTexture(int w, int h) =>
        _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.R8G8B8A8_UNorm,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.RenderTarget | BindFlags.ShaderResource,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        });

    /// <summary>喂入一张新的全尺寸 RGBA8 源帧；之后 GetGeneratedTexture 是它与上一帧之间的中间帧。</summary>
    public void Run(ID3D11Texture2D frameRgba)
    {
        ArgumentNullException.ThrowIfNull(frameRgba);
        if (!ReferenceEquals(frameRgba, _curFrame))
        {
            _curSrv?.Dispose();
            _curSrv = _device.CreateShaderResourceView(frameRgba);
            _curFrame = frameRgba;
        }

        if (_fidx >= 1)
        {
            _context.VSSetShader(_vs);
            _context.PSSetShader(_ps);
            _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
            _context.RSSetViewports(new[] { new Viewport(0, 0, _w, _h, 0f, 1f) });
            _context.PSSetSamplers(0, new[] { _sampler });
            _context.PSSetShaderResources(0, new[] { _prevSrv, _curSrv! });
            for (int i = 0; i < _generatedFrames; i++)
            {
                _cbArr[0] = _cbs[i];
                _context.PSSetConstantBuffers(0, _cbArr);
                _context.OMSetRenderTargets(_midRtv[i], null);
                _context.Draw(3, 0);
            }
            _context.OMSetRenderTargets(Array.Empty<ID3D11RenderTargetView>(), null);
        }

        // 当前帧留作下一帧的“上一帧”
        _context.CopyResource(_prev, frameRgba);
        _fidx++;
    }

    public ID3D11Texture2D GetGeneratedTexture(int index) => _mid[index];

    public void Dispose()
    {
        _curSrv?.Dispose();
        _curSrv = null;
        _curFrame = null;
        foreach (var v in _midRtv) v?.Dispose();
        foreach (var t in _mid) t?.Dispose();
        foreach (var b in _cbs) b?.Dispose();
        _prevSrv?.Dispose();
        _prev?.Dispose();
        _vs?.Dispose();
        _ps?.Dispose();
        _sampler?.Dispose();
    }
}
