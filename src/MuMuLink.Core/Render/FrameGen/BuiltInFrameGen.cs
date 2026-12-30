using System.Runtime.InteropServices;
using MuMuLink.Core.Utils;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MuMuLink.Core.Render.FrameGen;

/// <summary>
/// 内置补帧（方案 B）：完全不依赖 Lossless.dll / 小黄鸭，程序自带 cs_5_0 计算着色器管线。
/// 思路与 AMD FidelityFX Optical Flow / AFMF、DroidDeck Win-FG 一致：
///   1) 亮度降到 1/4（flow）与 1/8（half）两级；
///   2) 粗级（1/8）±6 像素块匹配估光流，细级（1/4）在粗光流基础上 ±2 精修（带小位移惩罚，平坦区自动趋近 0）；
///   3) 用光流把上一帧和当前帧分别双向 warp 到中间时刻 t，按 t 混合；颜色差大的遮挡处更多信任当前帧。
/// 任意 D3D11 显卡（NVIDIA / AMD / Intel / 核显）都能跑，不依赖 AMD 硬件特性。
/// </summary>
public sealed class BuiltInFrameGen : IFrameGenerator
{
    // ShaderSource 只能写 ASCII：中文注释会让 Vortice 的 Compiler.Compile 截错字符（已踩过的坑）。
    private const string ShaderSource = """
        cbuffer FG : register(b0)
        {
            uint W;
            uint H;
            uint FW;
            uint FH;
            uint HW;
            uint HH;
            float Phase;
            float Pad0;
        };

        // ---- 1) full-res RGBA -> flow-res luma (4x4 box) ----
        Texture2D<float4> srcTex : register(t0);
        RWTexture2D<float> lumaFlowOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSLumaFlow(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            uint bx = id.x * 4;
            uint by = id.y * 4;
            float sum = 0.0;
            [unroll] for (uint j = 0; j < 4; j++)
            {
                [unroll] for (uint i = 0; i < 4; i++)
                {
                    int px = (int)min(bx + i, W - 1);
                    int py = (int)min(by + j, H - 1);
                    float3 c = srcTex.Load(int3(px, py, 0)).rgb;
                    sum += dot(c, float3(0.2126, 0.7152, 0.0722));
                }
            }
            lumaFlowOut[uint2(id.x, id.y)] = sum * 0.0625;
        }

        // ---- 2) flow-res luma -> half-res luma (2x2 avg) ----
        Texture2D<float> lumaFlowSrc : register(t0);
        RWTexture2D<float> lumaHalfOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSLumaHalf(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= HW || id.y >= HH) return;
            int x0 = (int)min(id.x * 2, FW - 1);
            int y0 = (int)min(id.y * 2, FH - 1);
            int x1 = (int)min(id.x * 2 + 1, FW - 1);
            int y1 = (int)min(id.y * 2 + 1, FH - 1);
            float s = lumaFlowSrc.Load(int3(x0, y0, 0)) + lumaFlowSrc.Load(int3(x1, y0, 0))
                    + lumaFlowSrc.Load(int3(x0, y1, 0)) + lumaFlowSrc.Load(int3(x1, y1, 0));
            lumaHalfOut[uint2(id.x, id.y)] = s * 0.25;
        }

        // ---- 3) coarse block matching at half res (half-res pixels) ----
        Texture2D<float> l1Prev : register(t0);
        Texture2D<float> l1Cur : register(t1);
        RWTexture2D<float2> l1Out : register(u0);

        float CostL1(int2 p, int2 d)
        {
            float cost = 0.0;
            [unroll] for (int j = -1; j <= 1; j++)
            {
                [unroll] for (int i = -1; i <= 1; i++)
                {
                    int2 pc = p + int2(i, j);
                    int2 pp = pc + d;
                    pc.x = clamp(pc.x, 0, (int)HW - 1);
                    pc.y = clamp(pc.y, 0, (int)HH - 1);
                    pp.x = clamp(pp.x, 0, (int)HW - 1);
                    pp.y = clamp(pp.y, 0, (int)HH - 1);
                    cost += abs(l1Cur.Load(int3(pc, 0)) - l1Prev.Load(int3(pp, 0)));
                }
            }
            return cost + 0.003 * (abs((float)d.x) + abs((float)d.y));
        }

        [numthreads(8, 8, 1)]
        void CSFlowL1(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= HW || id.y >= HH) return;
            int2 p = int2((int)id.x, (int)id.y);
            float best = 1e9;
            int2 bestD = int2(0, 0);
            for (int dy = -6; dy <= 6; dy += 2)
            {
                for (int dx = -6; dx <= 6; dx += 2)
                {
                    float c = CostL1(p, int2(dx, dy));
                    if (c < best) { best = c; bestD = int2(dx, dy); }
                }
            }
            int2 baseD = bestD;
            for (int ry = -1; ry <= 1; ry++)
            {
                for (int rx = -1; rx <= 1; rx++)
                {
                    if (rx == 0 && ry == 0) continue;
                    int2 d = baseD + int2(rx, ry);
                    float c = CostL1(p, d);
                    if (c < best) { best = c; bestD = d; }
                }
            }
            l1Out[uint2(id.x, id.y)] = float2(bestD);
        }

        // ---- 4) refine at flow res (flow-res pixels), init = coarse * 2 ----
        Texture2D<float> l2Prev : register(t0);
        Texture2D<float> l2Cur : register(t1);
        Texture2D<float2> l2Low : register(t2);
        RWTexture2D<float2> l2Out : register(u0);

        float CostL2(int2 p, int2 d)
        {
            float cost = 0.0;
            [unroll] for (int j = -1; j <= 1; j++)
            {
                [unroll] for (int i = -1; i <= 1; i++)
                {
                    int2 pc = p + int2(i, j);
                    int2 pp = pc + d;
                    pc.x = clamp(pc.x, 0, (int)FW - 1);
                    pc.y = clamp(pc.y, 0, (int)FH - 1);
                    pp.x = clamp(pp.x, 0, (int)FW - 1);
                    pp.y = clamp(pp.y, 0, (int)FH - 1);
                    cost += abs(l2Cur.Load(int3(pc, 0)) - l2Prev.Load(int3(pp, 0)));
                }
            }
            return cost + 0.003 * (abs((float)d.x) + abs((float)d.y));
        }

        [numthreads(8, 8, 1)]
        void CSFlowL2(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            int2 p = int2((int)id.x, (int)id.y);
            int2 low = int2((int)min(id.x >> 1, HW - 1), (int)min(id.y >> 1, HH - 1));
            int2 init = int2(round(l2Low.Load(int3(low, 0)) * 2.0));
            float best = CostL2(p, init);
            int2 bestD = init;
            for (int ry = -2; ry <= 2; ry++)
            {
                for (int rx = -2; rx <= 2; rx++)
                {
                    if (rx == 0 && ry == 0) continue;
                    int2 d = init + int2(rx, ry);
                    float c = CostL2(p, d);
                    if (c < best) { best = c; bestD = d; }
                }
            }
            l2Out[uint2(id.x, id.y)] = float2(bestD);
        }

        // ---- 5) bidirectional warp + blend at phase t ----
        Texture2D<float4> wPrev : register(t0);
        Texture2D<float4> wCur : register(t1);
        Texture2D<float2> wFlow : register(t2);
        SamplerState wSmp : register(s0);
        RWTexture2D<float4> wMid : register(u0);

        [numthreads(8, 8, 1)]
        void CSWarp(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= W || id.y >= H) return;
            uint fx = min(id.x >> 2, FW - 1);
            uint fy = min(id.y >> 2, FH - 1);
            float2 o = wFlow.Load(int3((int)fx, (int)fy, 0));
            float t = Phase;
            float2 pos = float2((float)id.x + 0.5, (float)id.y + 0.5);
            float2 uvP = (pos + o * (4.0 * t)) / float2((float)W, (float)H);
            float2 uvC = (pos - o * (4.0 * (1.0 - t))) / float2((float)W, (float)H);
            float3 cp = wPrev.SampleLevel(wSmp, uvP, 0).rgb;
            float3 cc = wCur.SampleLevel(wSmp, uvC, 0).rgb;
            float3 col = lerp(cp, cc, t);
            float lp = dot(cp, float3(0.2126, 0.7152, 0.0722));
            float lc = dot(cc, float3(0.2126, 0.7152, 0.0722));
            float bias = saturate((abs(lp - lc) - 0.18) * 3.0) * 0.5;
            col = lerp(col, cc, bias);
            wMid[uint2(id.x, id.y)] = float4(col, 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct FgParams
    {
        public uint W, H, FW, FH, HW, HH;
        public float Phase, Pad0;
    }

    private sealed class Res : IDisposable
    {
        public ID3D11Texture2D Texture = null!;
        public ID3D11ShaderResourceView Srv = null!;
        public ID3D11UnorderedAccessView? Uav;
        public void Dispose()
        {
            Uav?.Dispose();
            Srv?.Dispose();
            Texture?.Dispose();
        }
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly int _generatedFrames;
    private readonly ID3D11ComputeShader _csLumaFlow, _csLumaHalf, _csFlowL1, _csFlowL2, _csWarp;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _cb;
    private readonly Res _prevFrame;
    private readonly Res[] _lumaFlow;
    private readonly Res[] _lumaHalf;
    private readonly Res _flowL1, _flowL2;
    private readonly Res[] _mid;
    private ID3D11Texture2D? _curFrame;
    private ID3D11ShaderResourceView? _curSrv;
    private long _fidx;

    // 每次 dispatch 前清空槽位：上一步残留的 UAV/SRV 会静默把输入置 NULL（LSFG 管线踩过的坑）
    private readonly ID3D11ShaderResourceView[] _clearSrvs = new ID3D11ShaderResourceView[4];
    private readonly ID3D11UnorderedAccessView[] _clearUavs = new ID3D11UnorderedAccessView[2];
    private readonly ID3D11Buffer[] _cbArr;

    public int Width { get; }
    public int Height { get; }
    public int FW { get; }
    public int FH { get; }
    public int HW { get; }
    public int HH { get; }

    public int GeneratedFrames => _generatedFrames;
    public bool HistoryReady => _fidx >= 2;

    public BuiltInFrameGen(ID3D11Device device, ID3D11DeviceContext context, int width, int height, int generatedFrames = 1)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(context);
        _device = device;
        _context = context;
        Width = width;
        Height = height;
        _generatedFrames = Math.Clamp(generatedFrames, 1, 3);
        if (width < 64 || height < 64)
            throw new ArgumentException($"分辨率 {width}x{height} 太小，不支持补帧");
        FW = Math.Max(8, width / 4);
        FH = Math.Max(8, height / 4);
        HW = Math.Max(4, FW / 2);
        HH = Math.Max(4, FH / 2);

        _csLumaFlow = MakeCs("CSLumaFlow");
        _csLumaHalf = MakeCs("CSLumaHalf");
        _csFlowL1 = MakeCs("CSFlowL1");
        _csFlowL2 = MakeCs("CSFlowL2");
        _csWarp = MakeCs("CSWarp");

        _sampler = _device.CreateSamplerState(SamplerDescription.LinearClamp);

        _cb = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<FgParams>(),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
            StructureByteStride = 0,
        });
        _cbArr = new[] { _cb };

        _prevFrame = NewTex(width, height, Format.R8G8B8A8_UNorm, uav: false);
        _lumaFlow = new[] { NewTex(FW, FH, Format.R16_Float, true), NewTex(FW, FH, Format.R16_Float, true) };
        _lumaHalf = new[] { NewTex(HW, HH, Format.R16_Float, true), NewTex(HW, HH, Format.R16_Float, true) };
        _flowL1 = NewTex(HW, HH, Format.R16G16_Float, true);
        _flowL2 = NewTex(FW, FH, Format.R16G16_Float, true);
        _mid = new Res[_generatedFrames];
        for (int i = 0; i < _mid.Length; i++)
            _mid[i] = NewTex(width, height, Format.R8G8B8A8_UNorm, true);

        UpdateCb(0.5f);
        Logger.I($"内置补帧管线就绪: {width}x{height} flow={FW}x{FH} x{_generatedFrames + 1}（不用小黄鸭）");
    }

    private ID3D11ComputeShader MakeCs(string entry)
    {
        var blob = Compiler.Compile(ShaderSource, entry, "mumulink_fg.hlsl", "cs_5_0");
        return _device.CreateComputeShader(blob.Span);
    }

    private Res NewTex(int w, int h, Format fmt, bool uav)
    {
        var tex = _device.CreateTexture2D(new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = fmt,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | (uav ? BindFlags.UnorderedAccess : BindFlags.None),
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        });
        var srv = _device.CreateShaderResourceView(tex);
        var u = uav ? _device.CreateUnorderedAccessView(tex) : null;
        return new Res { Texture = tex, Srv = srv, Uav = u };
    }

    private unsafe void UpdateCb(float phase)
    {
        var p = new FgParams
        {
            W = (uint)Width, H = (uint)Height,
            FW = (uint)FW, FH = (uint)FH,
            HW = (uint)HW, HH = (uint)HH,
            Phase = phase,
        };
        var r = _context.Map(_cb, 0, MapMode.WriteDiscard, MapFlags.None, out MappedSubresource map);
        r.CheckError();
        *(FgParams*)map.DataPointer = p;
        _context.Unmap(_cb, 0);
    }

    private void Dispatch(ID3D11ComputeShader cs, ID3D11ShaderResourceView[] srvs, ID3D11UnorderedAccessView[] uavs,
        int gx, int gy, bool withSampler = false)
    {
        _context.CSSetShaderResources(0, _clearSrvs);
        _context.CSSetUnorderedAccessViews(0, _clearUavs);
        _context.CSSetShader(cs);
        _context.CSSetConstantBuffers(0, _cbArr);
        _context.CSSetShaderResources(0, srvs);
        _context.CSSetUnorderedAccessViews(0, uavs);
        if (withSampler) _context.CSSetSamplers(0, new[] { _sampler });
        _context.Dispatch((uint)gx, (uint)gy, 1u);
    }

    private static int Div8(int v) => (v + 7) / 8;

    public void Run(ID3D11Texture2D frameRgba)
    {
        ArgumentNullException.ThrowIfNull(frameRgba);
        if (!ReferenceEquals(frameRgba, _curFrame))
        {
            _curSrv?.Dispose();
            _curSrv = _device.CreateShaderResourceView(frameRgba);
            _curFrame = frameRgba;
        }
        var curSrv = _curSrv!;

        int slot = (int)(_fidx & 1);
        int prevSlot = slot ^ 1;

        UpdateCb(0.5f);
        // 1) 当前帧亮度降采样：flow(1/4) 与 half(1/8)
        Dispatch(_csLumaFlow, new[] { curSrv }, new[] { _lumaFlow[slot].Uav! }, Div8(FW), Div8(FH));
        Dispatch(_csLumaHalf, new[] { _lumaFlow[slot].Srv }, new[] { _lumaHalf[slot].Uav! }, Div8(HW), Div8(HH));

        // 2) 第 2 帧起：上一帧与当前帧之间算光流，再按各相位合成中间帧
        if (_fidx >= 1)
        {
            Dispatch(_csFlowL1, new[] { _lumaHalf[prevSlot].Srv, _lumaHalf[slot].Srv },
                new[] { _flowL1.Uav! }, Div8(HW), Div8(HH));
            Dispatch(_csFlowL2, new[] { _lumaFlow[prevSlot].Srv, _lumaFlow[slot].Srv, _flowL1.Srv },
                new[] { _flowL2.Uav! }, Div8(FW), Div8(FH));
            for (int i = 0; i < _generatedFrames; i++)
            {
                UpdateCb((i + 1f) / (_generatedFrames + 1f));
                Dispatch(_csWarp, new[] { _prevFrame.Srv, curSrv, _flowL2.Srv },
                    new[] { _mid[i].Uav! }, Div8(Width), Div8(Height), withSampler: true);
            }
        }

        // 3) 当前帧留作下一帧的「上一帧」；清掉 CS 绑定，免得和后面的像素着色器抢纹理
        _context.CopyResource(_prevFrame.Texture, frameRgba);
        _fidx++;
        _context.CSSetShaderResources(0, _clearSrvs);
        _context.CSSetUnorderedAccessViews(0, _clearUavs);
    }

    public ID3D11Texture2D GetGeneratedTexture(int index) => _mid[index].Texture;

    public void Dispose()
    {
        _curSrv?.Dispose();
        _curSrv = null;
        _curFrame = null;
        _csLumaFlow.Dispose();
        _csLumaHalf.Dispose();
        _csFlowL1.Dispose();
        _csFlowL2.Dispose();
        _csWarp.Dispose();
        _sampler.Dispose();
        _cb.Dispose();
        _prevFrame.Dispose();
        foreach (var r in _lumaFlow) r.Dispose();
        foreach (var r in _lumaHalf) r.Dispose();
        _flowL1.Dispose();
        _flowL2.Dispose();
        foreach (var r in _mid) r.Dispose();
    }
}
