using System.Runtime.InteropServices;
using MuMuLink.Core.Utils;
using Vortice.D3DCompiler;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MuMuLink.Core.Render.FrameGen;

/// <summary>
/// 内置补帧（方案 B）：完全不依赖 Lossless.dll / 小黄鸭，程序自带 cs_5_0 计算着色器管线。
/// 思路与 AMD FidelityFX Optical Flow / AFMF、FFmpeg minterpolate、Lossless Scaling LSFG 一致：
///   1) 亮度降到 flow 级（默认 1/2 精细，或 1/4 标准），再降到 coarse（再 1/2）与 coarsest（再 1/2）共三级金字塔；
///   2) coarsest 级大范围块匹配抓住大位移，coarse 级在其基础上精修，fine 级再精修并同时输出匹配残差；
///   3) 两帧各算一遍光流（正向 cur→prev 与反向 prev→cur），流场过 3x3 中值滤剔除离群矢量 + 3x3 高斯平滑压块缝；
///   4) 用前向-后向一致性检查 + 匹配残差 + 越界判定合成置信度掩码；低置信（遮挡 / 场景切换 / 超出搜索范围）
///      回退到同位置最近的真帧，绝不把坏矢量硬画出来；
///   5) 用光流把上一帧和当前帧双向 warp 到中间时刻 t，按 t 混合，颜色差大的地方更多信任当前帧。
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
            uint CW;
            uint CH;
            uint CW2;
            uint CH2;
            uint FlowDiv;
            uint Ratio;
            uint CoarseR;
            uint CoarseStep;
            uint CoarseR2;
            uint CoarseStep2;
            uint FineR;
            float Phase;
            float OcclLo;
            float OcclHi;
            float ErrLo;
            float ErrHi;
            float Pad0;
            float Pad1;
            float Pad2;
            float Pad3;
        };

        // ---- 1) full-res RGBA -> flow-res luma (FlowDiv x FlowDiv box) ----
        Texture2D<float4> srcTex : register(t0);
        RWTexture2D<float> lumaFlowOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSLumaFlow(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            uint bx = id.x * FlowDiv;
            uint by = id.y * FlowDiv;
            float sum = 0.0;
            for (uint j = 0; j < FlowDiv; j++)
            {
                for (uint i = 0; i < FlowDiv; i++)
                {
                    int px = (int)min(bx + i, W - 1);
                    int py = (int)min(by + j, H - 1);
                    float3 c = srcTex.Load(int3(px, py, 0)).rgb;
                    sum += dot(c, float3(0.2126, 0.7152, 0.0722));
                }
            }
            lumaFlowOut[uint2(id.x, id.y)] = sum / (float)(FlowDiv * FlowDiv);
        }

        // ---- 2) flow-res luma -> coarse-res luma (Ratio x Ratio avg) ----
        Texture2D<float> lumaFlowSrc : register(t0);
        RWTexture2D<float> lumaCoarseOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSLumaCoarse(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= CW || id.y >= CH) return;
            uint bx = id.x * Ratio;
            uint by = id.y * Ratio;
            float sum = 0.0;
            for (uint j = 0; j < Ratio; j++)
            {
                for (uint i = 0; i < Ratio; i++)
                {
                    int px = (int)min(bx + i, FW - 1);
                    int py = (int)min(by + j, FH - 1);
                    sum += lumaFlowSrc.Load(int3(px, py, 0));
                }
            }
            lumaCoarseOut[uint2(id.x, id.y)] = sum / (float)(Ratio * Ratio);
        }

        // ---- 2b) coarse-res luma -> coarsest luma (2x2 avg) ----
        Texture2D<float> lcSrc : register(t0);
        RWTexture2D<float> lc2Out : register(u0);

        [numthreads(8, 8, 1)]
        void CSLumaCoarse2(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= CW2 || id.y >= CH2) return;
            uint bx = id.x * 2;
            uint by = id.y * 2;
            float sum = 0.0;
            for (uint j = 0; j < 2; j++)
            {
                for (uint i = 0; i < 2; i++)
                {
                    int px = (int)min(bx + i, CW - 1);
                    int py = (int)min(by + j, CH - 1);
                    sum += lcSrc.Load(int3(px, py, 0));
                }
            }
            lc2Out[uint2(id.x, id.y)] = sum * 0.25;
        }

        // ---- 3a) coarsest block matching (wide search, captures large motion) ----
        Texture2D<float> c2Prev : register(t0);
        Texture2D<float> c2Cur : register(t1);
        RWTexture2D<float2> c2Out : register(u0);

        float CostC2(int2 p, int2 d)
        {
            float cost = 0.0;
            [unroll] for (int j = -1; j <= 1; j++)
            {
                [unroll] for (int i = -1; i <= 1; i++)
                {
                    int2 pc = p + int2(i, j);
                    int2 pp = pc + d;
                    pc.x = clamp(pc.x, 0, (int)CW2 - 1);
                    pc.y = clamp(pc.y, 0, (int)CH2 - 1);
                    pp.x = clamp(pp.x, 0, (int)CW2 - 1);
                    pp.y = clamp(pp.y, 0, (int)CH2 - 1);
                    cost += abs(c2Cur.Load(int3(pc, 0)) - c2Prev.Load(int3(pp, 0)));
                }
            }
            return cost + 0.003 * (abs((float)d.x) + abs((float)d.y));
        }

        [numthreads(8, 8, 1)]
        void CSFlowCoarse2(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= CW2 || id.y >= CH2) return;
            int2 p = int2((int)id.x, (int)id.y);
            float best = 1e9;
            int2 bestD = int2(0, 0);
            int r = (int)CoarseR2;
            int st = (int)CoarseStep2;
            for (int dy = -r; dy <= r; dy += st)
            {
                for (int dx = -r; dx <= r; dx += st)
                {
                    float c = CostC2(p, int2(dx, dy));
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
                    float c = CostC2(p, d);
                    if (c < best) { best = c; bestD = d; }
                }
            }
            c2Out[uint2(id.x, id.y)] = float2(bestD);
        }

        // ---- 3b) coarse block matching, initialised by the coarsest level ----
        Texture2D<float> c1Prev : register(t0);
        Texture2D<float> c1Cur : register(t1);
        Texture2D<float2> c1Init : register(t2);
        RWTexture2D<float2> c1Out : register(u0);

        float CostC(int2 p, int2 d)
        {
            float cost = 0.0;
            [unroll] for (int j = -1; j <= 1; j++)
            {
                [unroll] for (int i = -1; i <= 1; i++)
                {
                    int2 pc = p + int2(i, j);
                    int2 pp = pc + d;
                    pc.x = clamp(pc.x, 0, (int)CW - 1);
                    pc.y = clamp(pc.y, 0, (int)CH - 1);
                    pp.x = clamp(pp.x, 0, (int)CW - 1);
                    pp.y = clamp(pp.y, 0, (int)CH - 1);
                    cost += abs(c1Cur.Load(int3(pc, 0)) - c1Prev.Load(int3(pp, 0)));
                }
            }
            return cost + 0.003 * (abs((float)d.x) + abs((float)d.y));
        }

        [numthreads(8, 8, 1)]
        void CSFlowCoarse(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= CW || id.y >= CH) return;
            int2 p = int2((int)id.x, (int)id.y);
            int2 q = int2(min(p.x >> 1, (int)CW2 - 1), min(p.y >> 1, (int)CH2 - 1));
            int2 init = int2(round(c1Init.Load(int3(q, 0)) * 2.0));
            int r = (int)CoarseR;
            // keep the zero-motion candidate so flat areas stay at zero
            float best = CostC(p, int2(0, 0));
            int2 bestD = int2(0, 0);
            for (int dy = -r; dy <= r; dy++)
            {
                for (int dx = -r; dx <= r; dx++)
                {
                    int2 d = init + int2(dx, dy);
                    float c = CostC(p, d);
                    if (c < best) { best = c; bestD = d; }
                }
            }
            c1Out[uint2(id.x, id.y)] = float2(bestD);
        }

        // ---- 4) refine at flow res, init = coarse * Ratio; also emit match residual ----
        Texture2D<float> f2Prev : register(t0);
        Texture2D<float> f2Cur : register(t1);
        Texture2D<float2> f2Low : register(t2);
        RWTexture2D<float2> f2Out : register(u0);
        RWTexture2D<float> f2Cost : register(u1);

        float CostF(int2 p, int2 d)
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
                    cost += abs(f2Cur.Load(int3(pc, 0)) - f2Prev.Load(int3(pp, 0)));
                }
            }
            return cost + 0.003 * (abs((float)d.x) + abs((float)d.y));
        }

        [numthreads(8, 8, 1)]
        void CSFlowFine(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            int2 p = int2((int)id.x, (int)id.y);
            int rt = (int)Ratio;
            int2 low = int2(min(p.x / rt, (int)CW - 1), min(p.y / rt, (int)CH - 1));
            int2 init = int2(round(f2Low.Load(int3(low, 0)) * (float)rt));
            int fr = (int)FineR;
            float best = CostF(p, init);
            int2 bestD = init;
            for (int ry = -fr; ry <= fr; ry++)
            {
                for (int rx = -fr; rx <= fr; rx++)
                {
                    if (rx == 0 && ry == 0) continue;
                    int2 d = init + int2(rx, ry);
                    float c = CostF(p, d);
                    if (c < best) { best = c; bestD = d; }
                }
            }
            // sub-pixel refinement: parabola fit on the cost curve of each axis
            float cL = CostF(p, bestD + int2(-1, 0));
            float cR = CostF(p, bestD + int2(1, 0));
            float cM = CostF(p, bestD + int2(0, -1));
            float cP = CostF(p, bestD + int2(0, 1));
            float denX = 2.0 * (cL - 2.0 * best + cR);
            float denY = 2.0 * (cM - 2.0 * best + cP);
            float sx = denX > 1e-4 ? (cL - cR) / denX : 0.0;
            float sy = denY > 1e-4 ? (cM - cP) / denY : 0.0;
            sx = clamp(sx, -0.5, 0.5);
            sy = clamp(sy, -0.5, 0.5);
            f2Out[uint2(id.x, id.y)] = float2(bestD) + float2(sx, sy);
            // pure SAD (penalty removed) normalised to mean abs luma error in [0,1]
            float pen = 0.003 * (abs((float)bestD.x) + abs((float)bestD.y));
            f2Cost[uint2(id.x, id.y)] = saturate((best - pen) / 9.0);
        }

        // ---- 4b) 3x3 median of the vector field: kills isolated mis-matched blocks ----
        Texture2D<float2> mSrc : register(t0);
        RWTexture2D<float2> mOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSFlowMed(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            float vx[9];
            float vy[9];
            int k = 0;
            for (int j = -1; j <= 1; j++)
            {
                for (int i = -1; i <= 1; i++)
                {
                    int sx = min(max((int)id.x + i, 0), (int)FW - 1);
                    int sy = min(max((int)id.y + j, 0), (int)FH - 1);
                    float2 c = mSrc.Load(int3(sx, sy, 0));
                    vx[k] = c.x;
                    vy[k] = c.y;
                    k++;
                }
            }
            for (int a = 0; a < 8; a++)
            {
                for (int b = 0; b < 8 - a; b++)
                {
                    if (vx[b] > vx[b + 1]) { float t = vx[b]; vx[b] = vx[b + 1]; vx[b + 1] = t; }
                    if (vy[b] > vy[b + 1]) { float t = vy[b]; vy[b] = vy[b + 1]; vy[b + 1] = t; }
                }
            }
            mOut[uint2(id.x, id.y)] = float2(vx[4], vy[4]);
        }

        // ---- 4c) 3x3 gaussian blend of the vector field: softens block seams ----
        Texture2D<float2> smSrc : register(t0);
        RWTexture2D<float2> smOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSFlowSmooth(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            float2 acc = float2(0, 0);
            float wsum = 0.0;
            for (int j = -1; j <= 1; j++)
            {
                for (int i = -1; i <= 1; i++)
                {
                    int sx = min(max((int)id.x + i, 0), (int)FW - 1);
                    int sy = min(max((int)id.y + j, 0), (int)FH - 1);
                    float w = (i == 0 && j == 0) ? 4.0 : ((i == 0 || j == 0) ? 2.0 : 1.0);
                    acc += smSrc.Load(int3(sx, sy, 0)) * w;
                    wsum += w;
                }
            }
            smOut[uint2(id.x, id.y)] = acc / wsum;
        }

        // ---- 4d) confidence: forward-backward consistency + match residual + range ----
        Texture2D<float2> cfF : register(t0);
        Texture2D<float2> cfG : register(t1);
        Texture2D<float> cfErrF : register(t2);
        Texture2D<float> cfErrG : register(t3);
        SamplerState cfSmp : register(s0);
        RWTexture2D<float> cfOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSFlowConf(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            int2 p = int2((int)id.x, (int)id.y);
            float2 f = cfF.Load(int3(p, 0));
            // sample reverse flow G at the position F points to (p + F), in flow texels
            float2 gpos = float2(p) + f + 0.5;
            float2 uv = gpos / float2((float)FW, (float)FH);
            float2 g = cfG.SampleLevel(cfSmp, uv, 0);
            float rc = length(f + g);
            float occ = smoothstep(OcclLo, OcclHi, rc);
            float err = max(cfErrF.Load(int3(p, 0)), cfErrG.Load(int3(p, 0)));
            float lowm = smoothstep(ErrLo, ErrHi, err);
            float2 src = float2(p) + f;
            float outr = 0.0;
            if (src.x < 0.0 || src.y < 0.0 || src.x > (float)(FW - 1) || src.y > (float)(FH - 1)) outr = 1.0;
            cfOut[uint2(id.x, id.y)] = saturate((1.0 - occ) * (1.0 - lowm) * (1.0 - outr));
        }

        // ---- 4e) 3x3 blur of the confidence mask: removes isolated mis-flags ----
        Texture2D<float> csSrc : register(t0);
        RWTexture2D<float> csOut : register(u0);

        [numthreads(8, 8, 1)]
        void CSConfSmooth(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= FW || id.y >= FH) return;
            float acc = 0.0;
            for (int j = -1; j <= 1; j++)
            {
                for (int i = -1; i <= 1; i++)
                {
                    int sx = min(max((int)id.x + i, 0), (int)FW - 1);
                    int sy = min(max((int)id.y + j, 0), (int)FH - 1);
                    acc += csSrc.Load(int3(sx, sy, 0));
                }
            }
            csOut[uint2(id.x, id.y)] = acc / 9.0;
        }

        // ---- 5) bidirectional warp + blend at phase t, with confidence fallback ----
        Texture2D<float4> wPrev : register(t0);
        Texture2D<float4> wCur : register(t1);
        Texture2D<float2> wFlow : register(t2);
        Texture2D<float> wConf : register(t3);
        SamplerState wSmp : register(s0);
        RWTexture2D<float4> wMid : register(u0);

        [numthreads(8, 8, 1)]
        void CSWarp(uint3 id : SV_DispatchThreadID)
        {
            if (id.x >= W || id.y >= H) return;
            float t = Phase;
            float2 pos = float2((float)id.x + 0.5, (float)id.y + 0.5);
            float2 size = float2((float)W, (float)H);
            float2 uv = pos / size;
            float2 o = wFlow.SampleLevel(wSmp, uv, 0).xy;
            float fd = (float)FlowDiv;
            float2 uvP = (pos + o * (fd * t)) / size;
            float2 uvC = (pos - o * (fd * (1.0 - t))) / size;
            float3 cp = wPrev.SampleLevel(wSmp, uvP, 0).rgb;
            float3 cc = wCur.SampleLevel(wSmp, uvC, 0).rgb;
            float3 col = lerp(cp, cc, t);
            float lp = dot(cp, float3(0.2126, 0.7152, 0.0722));
            float lc = dot(cc, float3(0.2126, 0.7152, 0.0722));
            float bias = saturate((abs(lp - lc) - 0.18) * 3.0) * 0.5;
            col = lerp(col, cc, bias);
            // low-confidence areas (occlusion / scene cut / out of search range) fall
            // back to the nearest real frame at the same pixel instead of a bad warp
            float c = wConf.SampleLevel(wSmp, uv, 0);
            float w = smoothstep(0.05, 0.6, c);
            float3 fp = wPrev.SampleLevel(wSmp, uv, 0).rgb;
            float3 fc = wCur.SampleLevel(wSmp, uv, 0).rgb;
            float3 fallback = (t < 0.5) ? fp : fc;
            col = lerp(fallback, col, w);
            wMid[uint2(id.x, id.y)] = float4(col, 1.0);
        }
        """;

    [StructLayout(LayoutKind.Sequential)]
    private struct FgParams
    {
        public uint W, H, FW, FH, CW, CH, CW2, CH2, FlowDiv, Ratio, CoarseR, CoarseStep, CoarseR2, CoarseStep2, FineR;
        public float Phase, OcclLo, OcclHi, ErrLo, ErrHi, Pad0, Pad1, Pad2, Pad3;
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
    private readonly uint CoarseR, CoarseStep, CoarseR2, CoarseStep2, FineR;
    private readonly ID3D11ComputeShader _csLumaFlow, _csLumaCoarse, _csLumaCoarse2;
    private readonly ID3D11ComputeShader _csFlowCoarse2, _csFlowCoarse, _csFlowFine;
    private readonly ID3D11ComputeShader _csFlowMed, _csFlowSmooth, _csFlowConf, _csConfSmooth, _csWarp;
    private readonly ID3D11SamplerState _sampler;
    private readonly ID3D11Buffer _cb;
    private readonly Res _prevFrame;
    private readonly Res[] _lumaFlow;
    private readonly Res[] _lumaCoarse;
    private readonly Res[] _lumaCoarse2;
    private readonly Res _flowFCoarse2, _flowFCoarse, _flowFFine, _costF, _flowFMed, _flowFSmooth;
    private readonly Res _flowGCoarse2, _flowGCoarse, _flowGFine, _costG, _flowGMed, _flowGSmooth;
    private readonly Res _confRaw, _conf;
    private readonly Res[] _mid;
    private ID3D11Texture2D? _curFrame;
    private ID3D11ShaderResourceView? _curSrv;
    private long _fidx;

    // 每次 dispatch 前清空槽位：上一步残留的 UAV/SRV 会静默把输入置 NULL（LSFG 管线踩过的坑）
    private readonly ID3D11ShaderResourceView[] _clearSrvs = new ID3D11ShaderResourceView[8];
    private readonly ID3D11UnorderedAccessView[] _clearUavs = new ID3D11UnorderedAccessView[4];
    private readonly ID3D11Buffer[] _cbArr;

    public int Width { get; }
    public int Height { get; }
    public int FW { get; }
    public int FH { get; }
    public int CW { get; }
    public int CH { get; }
    public int CW2 { get; }
    public int CH2 { get; }
    /// <summary>光流分辨率分母：4 = 标准（一个矢量管原画面 4x4），2 = 精细（2x2，方块更细、更准但更吃显卡）。</summary>
    public int FlowDiv { get; }

    public int GeneratedFrames => _generatedFrames;
    public bool HistoryReady => _fidx >= 2;

    public BuiltInFrameGen(ID3D11Device device, ID3D11DeviceContext context, int width, int height, int generatedFrames = 1, int flowDiv = 4)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(context);
        _device = device;
        _context = context;
        Width = width;
        Height = height;
        _generatedFrames = Math.Clamp(generatedFrames, 1, 3);
        FlowDiv = flowDiv == 2 ? 2 : 4;
        if (width < 64 || height < 64)
            throw new ArgumentException($"分辨率 {width}x{height} 太小，不支持补帧");
        FW = Math.Max(8, width / FlowDiv);
        FH = Math.Max(8, height / FlowDiv);
        CW = Math.Max(4, FW / 2);
        CH = Math.Max(4, FH / 2);
        CW2 = Math.Max(4, CW / 2);
        CH2 = Math.Max(4, CH / 2);
        // 三级金字塔：coarsest 宽搜索抓大位移，coarse/fine 逐级精修
        CoarseR2 = 10u;     // coarsest 搜索半径（coarse2 texel）
        CoarseStep2 = 2u;
        CoarseR = 4u;       // coarse 精修半径（coarse texel）
        CoarseStep = 1u;
        FineR = FlowDiv == 2 ? 3u : 2u;

        _csLumaFlow = MakeCs("CSLumaFlow");
        _csLumaCoarse = MakeCs("CSLumaCoarse");
        _csLumaCoarse2 = MakeCs("CSLumaCoarse2");
        _csFlowCoarse2 = MakeCs("CSFlowCoarse2");
        _csFlowCoarse = MakeCs("CSFlowCoarse");
        _csFlowFine = MakeCs("CSFlowFine");
        _csFlowMed = MakeCs("CSFlowMed");
        _csFlowSmooth = MakeCs("CSFlowSmooth");
        _csFlowConf = MakeCs("CSFlowConf");
        _csConfSmooth = MakeCs("CSConfSmooth");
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
        _lumaCoarse = new[] { NewTex(CW, CH, Format.R16_Float, true), NewTex(CW, CH, Format.R16_Float, true) };
        _lumaCoarse2 = new[] { NewTex(CW2, CH2, Format.R16_Float, true), NewTex(CW2, CH2, Format.R16_Float, true) };

        _flowFCoarse2 = NewTex(CW2, CH2, Format.R16G16_Float, true);
        _flowFCoarse = NewTex(CW, CH, Format.R16G16_Float, true);
        _flowFFine = NewTex(FW, FH, Format.R16G16_Float, true);
        _costF = NewTex(FW, FH, Format.R16_Float, true);
        _flowFMed = NewTex(FW, FH, Format.R16G16_Float, true);
        _flowFSmooth = NewTex(FW, FH, Format.R16G16_Float, true);

        _flowGCoarse2 = NewTex(CW2, CH2, Format.R16G16_Float, true);
        _flowGCoarse = NewTex(CW, CH, Format.R16G16_Float, true);
        _flowGFine = NewTex(FW, FH, Format.R16G16_Float, true);
        _costG = NewTex(FW, FH, Format.R16_Float, true);
        _flowGMed = NewTex(FW, FH, Format.R16G16_Float, true);
        _flowGSmooth = NewTex(FW, FH, Format.R16G16_Float, true);

        _confRaw = NewTex(FW, FH, Format.R16_Float, true);
        _conf = NewTex(FW, FH, Format.R16_Float, true);

        _mid = new Res[_generatedFrames];
        for (int i = 0; i < _mid.Length; i++)
            _mid[i] = NewTex(width, height, Format.R8G8B8A8_UNorm, true);

        UpdateCb(0.5f);
        Logger.I($"内置补帧管线就绪: {width}x{height} flow={FW}x{FH} x{_generatedFrames + 1}"
                 + (FlowDiv == 2 ? "（精细+双向流+置信度）" : "（双向流+置信度）") + "（不用小黄鸭）");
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
            CW = (uint)CW, CH = (uint)CH,
            CW2 = (uint)CW2, CH2 = (uint)CH2,
            FlowDiv = (uint)FlowDiv,
            Ratio = 2,
            CoarseR = CoarseR,
            CoarseStep = CoarseStep,
            CoarseR2 = CoarseR2,
            CoarseStep2 = CoarseStep2,
            FineR = FineR,
            Phase = phase,
            OcclLo = 1.5f,   // forward-backward consistency residual (flow texels)
            OcclHi = 4.0f,
            ErrLo = 0.05f,   // normalised mean-abs luma match error
            ErrHi = 0.18f,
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
        // 1) 当前帧亮度降到三级金字塔
        Dispatch(_csLumaFlow, new[] { curSrv }, new[] { _lumaFlow[slot].Uav! }, Div8(FW), Div8(FH));
        Dispatch(_csLumaCoarse, new[] { _lumaFlow[slot].Srv }, new[] { _lumaCoarse[slot].Uav! }, Div8(CW), Div8(CH));
        Dispatch(_csLumaCoarse2, new[] { _lumaCoarse[slot].Srv }, new[] { _lumaCoarse2[slot].Uav! }, Div8(CW2), Div8(CH2));

        // 2) 第 2 帧起：算正向 F（cur(p) ≈ prev(p+F)）与反向 G（prev(q) ≈ cur(q+G)）
        if (_fidx >= 1)
        {
            // Forward F
            Dispatch(_csFlowCoarse2, new[] { _lumaCoarse2[prevSlot].Srv, _lumaCoarse2[slot].Srv },
                new[] { _flowFCoarse2.Uav! }, Div8(CW2), Div8(CH2));
            Dispatch(_csFlowCoarse, new[] { _lumaCoarse[prevSlot].Srv, _lumaCoarse[slot].Srv, _flowFCoarse2.Srv },
                new[] { _flowFCoarse.Uav! }, Div8(CW), Div8(CH));
            Dispatch(_csFlowFine, new[] { _lumaFlow[prevSlot].Srv, _lumaFlow[slot].Srv, _flowFCoarse.Srv },
                new[] { _flowFFine.Uav!, _costF.Uav! }, Div8(FW), Div8(FH));
            Dispatch(_csFlowMed, new[] { _flowFFine.Srv }, new[] { _flowFMed.Uav! }, Div8(FW), Div8(FH));
            Dispatch(_csFlowSmooth, new[] { _flowFMed.Srv }, new[] { _flowFSmooth.Uav! }, Div8(FW), Div8(FH));

            // Reverse G (swap prev/cur roles)
            Dispatch(_csFlowCoarse2, new[] { _lumaCoarse2[slot].Srv, _lumaCoarse2[prevSlot].Srv },
                new[] { _flowGCoarse2.Uav! }, Div8(CW2), Div8(CH2));
            Dispatch(_csFlowCoarse, new[] { _lumaCoarse[slot].Srv, _lumaCoarse[prevSlot].Srv, _flowGCoarse2.Srv },
                new[] { _flowGCoarse.Uav! }, Div8(CW), Div8(CH));
            Dispatch(_csFlowFine, new[] { _lumaFlow[slot].Srv, _lumaFlow[prevSlot].Srv, _flowGCoarse.Srv },
                new[] { _flowGFine.Uav!, _costG.Uav! }, Div8(FW), Div8(FH));
            Dispatch(_csFlowMed, new[] { _flowGFine.Srv }, new[] { _flowGMed.Uav! }, Div8(FW), Div8(FH));
            Dispatch(_csFlowSmooth, new[] { _flowGMed.Srv }, new[] { _flowGSmooth.Uav! }, Div8(FW), Div8(FH));

            // Confidence mask: forward-backward consistency + match residual + range
            Dispatch(_csFlowConf, new[] { _flowFSmooth.Srv, _flowGSmooth.Srv, _costF.Srv, _costG.Srv },
                new[] { _confRaw.Uav! }, Div8(FW), Div8(FH), withSampler: true);
            Dispatch(_csConfSmooth, new[] { _confRaw.Srv }, new[] { _conf.Uav! }, Div8(FW), Div8(FH));

            // 3) 按各相位合成中间帧（低置信处回退到最近真帧）
            for (int i = 0; i < _generatedFrames; i++)
            {
                UpdateCb((i + 1f) / (_generatedFrames + 1f));
                Dispatch(_csWarp, new[] { _prevFrame.Srv, curSrv, _flowFSmooth.Srv, _conf.Srv },
                    new[] { _mid[i].Uav! }, Div8(Width), Div8(Height), withSampler: true);
            }
        }

        // 4) 当前帧留作下一帧的「上一帧」；清掉 CS 绑定，免得和后面的像素着色器抢纹理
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
        _csLumaCoarse.Dispose();
        _csLumaCoarse2.Dispose();
        _csFlowCoarse2.Dispose();
        _csFlowCoarse.Dispose();
        _csFlowFine.Dispose();
        _csFlowMed.Dispose();
        _csFlowSmooth.Dispose();
        _csFlowConf.Dispose();
        _csConfSmooth.Dispose();
        _csWarp.Dispose();
        _sampler.Dispose();
        _cb.Dispose();
        _prevFrame.Dispose();
        foreach (var r in _lumaFlow) r.Dispose();
        foreach (var r in _lumaCoarse) r.Dispose();
        foreach (var r in _lumaCoarse2) r.Dispose();
        _flowFCoarse2.Dispose();
        _flowFCoarse.Dispose();
        _flowFFine.Dispose();
        _costF.Dispose();
        _flowFMed.Dispose();
        _flowFSmooth.Dispose();
        _flowGCoarse2.Dispose();
        _flowGCoarse.Dispose();
        _flowGFine.Dispose();
        _costG.Dispose();
        _flowGMed.Dispose();
        _flowGSmooth.Dispose();
        _confRaw.Dispose();
        _conf.Dispose();
        foreach (var r in _mid) r.Dispose();
    }
}
