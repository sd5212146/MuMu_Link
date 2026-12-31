using System.Numerics;
using System.Runtime.InteropServices;
using MuMuLink.Core.Render.FrameGen;
using MuMuLink.Core.Utils;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace MuMuLink.Core.Render.Lsfg;

public enum LsfgQuality
{
    Quality = 0,
    Performance = 1,
}

public sealed class LsfgOptions
{
    /// <summary>光流分辨率比例。0.125~1.0，默认 0.25（越小越省、运动场越粗）。</summary>
    public float FlowScale { get; set; } = 0.25f;
    public LsfgQuality Quality { get; set; } = LsfgQuality.Quality;
    /// <summary>每帧源画面生成的中间帧数量（1=2x，2=3x，3=4x）。</summary>
    public int GeneratedFrames { get; set; } = 1;
}

/// <summary>
/// 与 lsfg-vk / Lossless 3.2.2 着色器里的 cbuffer 一致（48 字节，12 个 dword）。
/// </summary>
[StructLayout(LayoutKind.Sequential)]
internal struct LsfgConstantBuffer
{
    public uint InputOffsetX;
    public uint InputOffsetY;
    public uint FirstIter;
    public uint FirstIterS;
    public uint AdvancedColorKind;
    public uint HdrSupport;
    public float ResolutionInvScale;
    public float Timestamp;
    public float UiThreshold;
    public uint Pad0;
    public uint Pad1;
    public uint Pad2;
}

/// <summary>
/// 程序内 LSFG 补帧管线：直接执行用户自备 Lossless DLL 里的 DXBC compute 着色器（D3D11）。
/// 管线结构按 tico 的 lsfg-vk 2.0 复原：
///   每帧 prepass（mipmaps -> alpha0/1 -> beta0/1）
///   + 每个生成帧 main pass（gamma0/1 x7 -> delta0/1 x3 -> generate）。
/// 源帧用两张纹理 ping-pong，按 fidx 奇偶交替（source[0]=first, source[1]=second）。
/// 所有中间纹理都工作在 flow 分辨率域（默认 1/4），只有 source / dest 是全尺寸。
/// </summary>
public sealed class LsfgGenerator : IFrameGenerator
{
    private const Format FmtColor = Format.R8G8B8A8_UNorm;
    private const Format FmtLuma = Format.R8_UNorm;
    private const Format FmtHalf4 = Format.R16G16B16A16_Float;

    private sealed class GpuTex
    {
        public readonly ID3D11Texture2D Texture;
        public readonly ID3D11ShaderResourceView Srv;
        public readonly ID3D11UnorderedAccessView Uav;
        public readonly int W, H;

        public GpuTex(ID3D11Texture2D tex, ID3D11ShaderResourceView srv, ID3D11UnorderedAccessView uav, int w, int h)
        {
            Texture = tex;
            Srv = srv;
            Uav = uav;
            W = w;
            H = h;
        }
    }

    private sealed class Alpha0Stage
    {
        public int HalfW, HalfH, QuarterW, QuarterH;
        public GpuTex[] Temp0 = Array.Empty<GpuTex>();
        public GpuTex[] Temp1 = Array.Empty<GpuTex>();
        public GpuTex[] Images = Array.Empty<GpuTex>();
    }

    private sealed class Alpha1Stage
    {
        public int Temporal;
        public int W, H;
        public GpuTex[][] Images = Array.Empty<GpuTex[]>();
    }

    private sealed class Beta0Stage
    {
        public int W, H;
        public GpuTex[] Images = Array.Empty<GpuTex>();
    }

    private sealed class Beta1Stage
    {
        public int W, H;
        public GpuTex[] Temp0 = Array.Empty<GpuTex>();
        public GpuTex[] Temp1 = Array.Empty<GpuTex>();
        public GpuTex[] Images = Array.Empty<GpuTex>();
    }

    private sealed class Gamma0Stage
    {
        public int W, H;
        public GpuTex[] Images = Array.Empty<GpuTex>();
    }

    private sealed class Gamma1Stage
    {
        public int W, H;
        public GpuTex[] Temp0 = Array.Empty<GpuTex>();
        public GpuTex[] Temp1 = Array.Empty<GpuTex>();
        public GpuTex Image = null!;
    }

    private sealed class Delta0Stage
    {
        public int W, H;
        public GpuTex[] Images0 = Array.Empty<GpuTex>();
        public GpuTex[] Images1 = Array.Empty<GpuTex>();
    }

    private sealed class Delta1Stage
    {
        public int W, H;
        public GpuTex[] Temp0 = Array.Empty<GpuTex>();
        public GpuTex[] Temp1 = Array.Empty<GpuTex>();
        public GpuTex Image0 = null!;
        public GpuTex Image1 = null!;
    }

    private sealed class PassStages
    {
        public Gamma0Stage[] Gamma0 = Array.Empty<Gamma0Stage>();
        public Gamma1Stage[] Gamma1 = Array.Empty<Gamma1Stage>();
        public Delta0Stage[] Delta0 = Array.Empty<Delta0Stage>();
        public Delta1Stage[] Delta1 = Array.Empty<Delta1Stage>();
    }

    private readonly struct Step
    {
        public readonly ID3D11ComputeShader Shader;
        public readonly ID3D11ShaderResourceView[] Srvs;
        public readonly ID3D11UnorderedAccessView[] Uavs;
        public readonly ID3D11SamplerState[] Samplers;
        public readonly ID3D11Buffer[] Cb;
        public readonly int Gx, Gy;

        public Step(ID3D11ComputeShader shader, GpuTex[] srvs, GpuTex[] uavs,
            ID3D11SamplerState[] samplers, ID3D11Buffer cb, int gx, int gy)
        {
            Shader = shader;
            Srvs = new ID3D11ShaderResourceView[srvs.Length];
            for (int i = 0; i < srvs.Length; i++) Srvs[i] = srvs[i].Srv;
            Uavs = new ID3D11UnorderedAccessView[uavs.Length];
            for (int i = 0; i < uavs.Length; i++) Uavs[i] = uavs[i].Uav;
            Samplers = samplers;
            Cb = new[] { cb };
            Gx = gx;
            Gy = gy;
        }
    }

    private readonly ID3D11Device _device;
    private readonly ID3D11DeviceContext _context;
    private readonly List<IDisposable> _owned = new();
    private readonly int _generatedFrames;
    private readonly int _m;             // 中间图倍率：quality=2，performance=1
    private readonly float _flow;

    private readonly ID3D11SamplerState _bnb;
    private readonly ID3D11SamplerState _bnw;
    private readonly ID3D11SamplerState _eab;
    private readonly ID3D11Buffer _prepassCb;
    private readonly ID3D11Buffer[] _passCb;

    private readonly ID3D11ComputeShader _shMipmaps;
    private readonly ID3D11ComputeShader _shGenerate;
    private readonly ID3D11ComputeShader[] _shAlpha;
    private readonly ID3D11ComputeShader _shBeta0;
    private readonly ID3D11ComputeShader[] _shBeta1;
    private readonly ID3D11ComputeShader _shFinalize;
    private readonly ID3D11ComputeShader _shGamma0;       // 257，与 delta0 sets0 共用
    private readonly ID3D11ComputeShader _shDelta0Set1;   // 258
    private readonly ID3D11ComputeShader[] _shGamma1;     // 259..262
    private readonly ID3D11ComputeShader[] _shDelta1a;    // 263..266
    private readonly ID3D11ComputeShader[] _shDelta1b;    // 271..274

    private readonly GpuTex _black;
    private readonly GpuTex[] _source = new GpuTex[2];
    private readonly GpuTex[] _dest;
    private readonly GpuTex[] _mip = new GpuTex[7];
    private readonly Alpha0Stage[] _alpha0 = new Alpha0Stage[7];
    private readonly Alpha1Stage[] _alpha1 = new Alpha1Stage[7];
    private readonly Beta0Stage _beta0 = null!;
    private readonly Beta1Stage _beta1 = null!;
    private readonly PassStages[] _passes;
    private readonly Step[][] _plans = new Step[6][];
    // 每步先清空 CS 的 SRV/UAV 槽位：上一步的 UAV 会残留，若下一步把同一纹理绑到 SRV,
    // D3D11 会强制置 NULL 输入导致整帧算错（同一资源不能同时作输入和输出）。
    private readonly ID3D11ShaderResourceView[] _clearSrvs = new ID3D11ShaderResourceView[16];
    private readonly ID3D11UnorderedAccessView[] _clearUavs = new ID3D11UnorderedAccessView[8];

    private long _fidx;

    public int Width { get; }
    public int Height { get; }
    public int FlowW { get; }
    public int FlowH { get; }
    public int GeneratedFrames => _generatedFrames;
    /// <summary>已喂入的源帧数。</summary>
    public long FrameIndex => _fidx;
    /// <summary>时域历史是否已填满（前 2 帧只是预热，输出不可用）。</summary>
    public bool HistoryReady => _fidx >= 3;

    public LsfgGenerator(ID3D11Device device, ID3D11DeviceContext context,
        int width, int height, string dllPath, LsfgOptions? options = null)
    {
        _device = device;
        _context = context;
        Width = width;
        Height = height;

        var opt = options ?? new LsfgOptions();
        float flowScale = opt.FlowScale;
        if (!float.IsFinite(flowScale) || flowScale < 0.125f || flowScale > 1.0f) flowScale = 0.25f;
        _flow = 1.0f / flowScale;
        _generatedFrames = Math.Clamp(opt.GeneratedFrames, 1, 3);
        bool perf = opt.Quality == LsfgQuality.Performance;
        // performance 档不只是换 shader：中间图数量按参考实现减半（m=1 而不是 2），
        // 只加 shader 偏移却不改纹理规格会让 CS 绑错输入数量，输出整帧算错。
        int m = perf ? 1 : 2;
        _m = m;

        FlowW = (int)(width / _flow);
        FlowH = (int)(height / _flow);
        if (FlowW < 16 || FlowH < 16)
            throw new ArgumentException($"分辨率 {width}x{height} 太小，不支持补帧");

        // ---- 着色器 ----
        var res = LsfgResources.ReadRcData(dllPath);
        uint bias = perf ? 23u : 0u;
        _shMipmaps = LoadShader(res, 255);
        _shGenerate = LoadShader(res, 256);
        _shGamma0 = LoadShader(res, 257 + bias);
        _shDelta0Set1 = LoadShader(res, 258 + bias);
        _shGamma1 = new[] { LoadShader(res, 259 + bias), LoadShader(res, 260 + bias), LoadShader(res, 261 + bias), LoadShader(res, 262 + bias) };
        _shDelta1a = new[] { LoadShader(res, 263 + bias), LoadShader(res, 264 + bias), LoadShader(res, 265 + bias), LoadShader(res, 266 + bias) };
        _shAlpha = new[] { LoadShader(res, 267 + bias), LoadShader(res, 268 + bias), LoadShader(res, 269 + bias), LoadShader(res, 270 + bias) };
        _shDelta1b = new[] { LoadShader(res, 271 + bias), LoadShader(res, 272 + bias), LoadShader(res, 273 + bias), LoadShader(res, 274 + bias) };
        _shBeta0 = LoadShader(res, 275 + bias);
        _shBeta1 = new[] { LoadShader(res, 276 + bias), LoadShader(res, 277 + bias), LoadShader(res, 278 + bias) };
        _shFinalize = LoadShader(res, 279 + bias);

        // ---- 采样器：bnb=边界黑 / bnw=边界白 / eab=边缘钳制 ----
        _bnb = MakeSampler(TextureAddressMode.Border, new Color4(0, 0, 0, 0));
        _bnw = MakeSampler(TextureAddressMode.Border, new Color4(1, 1, 1, 1));
        _eab = MakeSampler(TextureAddressMode.Clamp, new Color4(0, 0, 0, 0));

        // ---- 常量缓冲 ----
        _prepassCb = MakeConstantBuffer(0, 1);
        _passCb = new ID3D11Buffer[_generatedFrames];
        for (int i = 0; i < _generatedFrames; i++)
            _passCb[i] = MakeConstantBuffer(i, _generatedFrames);

        // ---- 基础图像 ----
        _black = NewTex(4, 4, FmtColor);
        _context.ClearUnorderedAccessView(_black.Uav, new Vector4(0, 0, 0, 0));
        _source[0] = NewTex(width, height, FmtColor);
        _source[1] = NewTex(width, height, FmtColor);
        _dest = new GpuTex[_generatedFrames];
        for (int i = 0; i < _generatedFrames; i++)
            _dest[i] = NewTex(width, height, FmtColor);

        // mipmaps：flow 分辨率的 7 级亮度金字塔（R8）
        for (int i = 0; i < 7; i++)
            _mip[i] = NewTex(Shift(FlowW, i), Shift(FlowH, i), FmtLuma);

        // alpha0：每个 mip 级做 3 步（half -> half -> quarter）
        for (int i = 0; i < 7; i++)
        {
            int hw = (_mip[i].W + 1) >> 1, hh = (_mip[i].H + 1) >> 1;
            int qw = Math.Max(1, (hw + 1) >> 1), qh = Math.Max(1, (hh + 1) >> 1);
            _alpha0[i] = new Alpha0Stage
            {
                HalfW = Math.Max(1, hw), HalfH = Math.Max(1, hh), QuarterW = qw, QuarterH = qh,
                Temp0 = NewTexs(m, Math.Max(1, hw), Math.Max(1, hh), FmtColor),
                Temp1 = NewTexs(m, Math.Max(1, hw), Math.Max(1, hh), FmtColor),
                Images = NewTexs(2 * m, qw, qh, FmtColor),
            };
        }

        // alpha1：时域历史（mip0 保留 3 份，其余 2 份）
        for (int i = 0; i < 7; i++)
        {
            int temporal = i == 0 ? 3 : 2;
            var st = new Alpha1Stage { Temporal = temporal, W = _alpha0[i].QuarterW, H = _alpha0[i].QuarterH };
            st.Images = new GpuTex[temporal][];
            for (int t = 0; t < temporal; t++)
                st.Images[t] = NewTexs(2 * m, st.W, st.H, FmtColor);
            _alpha1[i] = st;
        }

        // beta0
        _beta0 = new Beta0Stage
        {
            W = _alpha1[0].W,
            H = _alpha1[0].H,
            Images = NewTexs(2, _alpha1[0].W, _alpha1[0].H, FmtColor),
        };

        // beta1（含 6 级 mip 输出，R8）
        _beta1 = new Beta1Stage
        {
            W = _beta0.W,
            H = _beta0.H,
            Temp0 = NewTexs(2, _beta0.W, _beta0.H, FmtColor),
            Temp1 = NewTexs(2, _beta0.W, _beta0.H, FmtColor),
            Images = new GpuTex[6],
        };
        for (int i = 0; i < 6; i++)
            _beta1.Images[i] = NewTex(Shift(_beta0.W, i), Shift(_beta0.H, i), FmtLuma);

        // 每个生成帧一套 main pass 资源（尺寸都很小，全在 flow 域的 1/4）
        _passes = new PassStages[_generatedFrames];
        for (int pi = 0; pi < _generatedFrames; pi++)
        {
            var p = new PassStages
            {
                Gamma0 = new Gamma0Stage[7],
                Gamma1 = new Gamma1Stage[7],
                Delta0 = new Delta0Stage[3],
                Delta1 = new Delta1Stage[3],
            };
            for (int j = 0; j < 7; j++)
            {
                int w = _alpha1[6 - j].W, h = _alpha1[6 - j].H;
                p.Gamma0[j] = new Gamma0Stage { W = w, H = h, Images = NewTexs(3, w, h, FmtColor) };
                p.Gamma1[j] = new Gamma1Stage
                {
                    W = w, H = h,
                    Temp0 = NewTexs(2 * m, w, h, FmtColor),
                    Temp1 = NewTexs(2 * m, w, h, FmtColor),
                    Image = NewTex(w, h, FmtHalf4),
                };
                if (j < 4) continue;
                int k = j - 4;
                p.Delta0[k] = new Delta0Stage
                {
                    W = w, H = h,
                    Images0 = NewTexs(3, w, h, FmtColor),
                    Images1 = NewTexs(m, w, h, FmtColor),
                };
                p.Delta1[k] = new Delta1Stage
                {
                    W = w, H = h,
                    Temp0 = NewTexs(2 * m, w, h, FmtColor),
                    Temp1 = NewTexs(2 * m, w, h, FmtColor),
                    Image0 = NewTex(w, h, FmtHalf4),
                    Image1 = NewTex(w, h, FmtHalf4),
                };
            }
            _passes[pi] = p;
        }

        // 6 个相位的静态调度计划（各周期性集合的最小公倍数：fidx % 6）
        for (int phase = 0; phase < 6; phase++)
            _plans[phase] = BuildPlan(phase);

        Logger.I($"LSFG 管线就绪: {width}x{height} flow={_flow:0.##} ({FlowW}x{FlowH}) " +
                 $"{(perf ? "performance" : "quality")} x{_generatedFrames + 1}");
    }

    /// <summary>
    /// 喂入一张新的全尺寸 RGBA8 源帧（与输出同尺寸）：先复制进 ping-pong 槽，再跑完本帧的 prepass 与 main pass。
    /// 之后 <see cref="GetGeneratedTexture"/> 就是两张源帧之间的中间帧。
    /// </summary>
    public void Run(ID3D11Texture2D frameRgba)
    {
        ArgumentNullException.ThrowIfNull(frameRgba);
        _context.CopyResource(_source[_fidx & 1].Texture, frameRgba);

        var plan = _plans[_fidx % 6];
        foreach (var s in plan)
        {
            _context.CSSetShaderResources(0, _clearSrvs);
            _context.CSSetUnorderedAccessViews(0, _clearUavs);
            _context.CSSetShader(s.Shader);
            _context.CSSetShaderResources(0, s.Srvs);
            _context.CSSetUnorderedAccessViews(0, s.Uavs);
            _context.CSSetSamplers(0, s.Samplers);
            _context.CSSetConstantBuffers(0, s.Cb);
            _context.Dispatch((uint)s.Gx, (uint)s.Gy, 1u);
        }
        _context.CSSetShaderResources(0, _clearSrvs);
        _context.CSSetUnorderedAccessViews(0, _clearUavs);
        _fidx++;
    }

    public ID3D11Texture2D GetGeneratedTexture(int index) => _dest[index].Texture;

    private Step[] BuildPlan(int phase)
    {
        var steps = new List<Step>(110);

        // ================= prepass =================
        steps.Add(MakeStep(_shMipmaps, new[] { _source[phase & 1] }, _mip, new[] { _bnb }, _prepassCb,
            MipGroups(FlowW), MipGroups(FlowH)));

        for (int i = 0; i < 7; i++)
        {
            int k = 6 - i;
            var a0 = _alpha0[k];
            int gx0 = Div8(a0.HalfW), gy0 = Div8(a0.HalfH);
            int gx1 = Div8(a0.QuarterW), gy1 = Div8(a0.QuarterH);
            steps.Add(MakeStep(_shAlpha[0], new[] { _mip[k] }, a0.Temp0, new[] { _bnb }, _prepassCb, gx0, gy0));
            steps.Add(MakeStep(_shAlpha[1], a0.Temp0, a0.Temp1, new[] { _bnb }, _prepassCb, gx0, gy0));
            steps.Add(MakeStep(_shAlpha[2], a0.Temp1, a0.Images, new[] { _bnb }, _prepassCb, gx1, gy1));
            var a1 = _alpha1[k];
            steps.Add(MakeStep(_shAlpha[3], a0.Images, a1.Images[phase % a1.Temporal], new[] { _bnb }, _prepassCb, gx1, gy1));
        }

        {
            int s = phase % 3;
            var srvs = new List<GpuTex>(12);
            srvs.AddRange(_alpha1[0].Images[(s + 1) % 3]);
            srvs.AddRange(_alpha1[0].Images[(s + 2) % 3]);
            srvs.AddRange(_alpha1[0].Images[s]);
            steps.Add(MakeStep(_shBeta0, srvs.ToArray(), _beta0.Images, new[] { _bnw }, _prepassCb,
                Div8(_beta0.W), Div8(_beta0.H)));
        }

        {
            var b1 = _beta1;
            int gx = Div8(b1.W), gy = Div8(b1.H);
            steps.Add(MakeStep(_shBeta1[0], _beta0.Images, b1.Temp0, new[] { _bnb }, _prepassCb, gx, gy));
            steps.Add(MakeStep(_shBeta1[1], b1.Temp0, b1.Temp1, new[] { _bnb }, _prepassCb, gx, gy));
            steps.Add(MakeStep(_shBeta1[2], b1.Temp1, b1.Temp0, new[] { _bnb }, _prepassCb, gx, gy));
            steps.Add(MakeStep(_shFinalize, b1.Temp0, b1.Images, new[] { _bnb }, _prepassCb,
                (b1.W + 31) >> 5, (b1.H + 31) >> 5));
        }

        // ================= main passes =================
        for (int pi = 0; pi < _generatedFrames; pi++)
        {
            var pass = _passes[pi];
            var cb = _passCb[pi];
            for (int j = 0; j < 7; j++)
            {
                var g0 = pass.Gamma0[j];
                var g1 = pass.Gamma1[j];
                int gx = Div8(g0.W), gy = Div8(g0.H);

                // gamma0（257）：alpha1[6-j] 的前后两个时域槽各 4 张 + additionalInput
                {
                    var a1 = _alpha1[6 - j].Images;
                    int n = a1.Length, si = phase % n;
                    var srvs = new List<GpuTex>(9);
                    srvs.AddRange(a1[(si + n - 1) % n]);
                    srvs.AddRange(a1[si]);
                    srvs.Add(j == 0 ? _black : pass.Gamma1[j - 1].Image);
                    steps.Add(MakeStep(_shGamma0, srvs.ToArray(), g0.Images, new[] { _bnw, _eab }, cb, gx, gy));
                }

                // gamma1：259/260/261 做 4 张 temp 的融合，262 合成 RGBA16F 的 gamma 图
                steps.Add(MakeStep(_shGamma1[0], g0.Images, g1.Temp0, new[] { _bnb }, cb, gx, gy));
                steps.Add(MakeStep(_shGamma1[1], g1.Temp0, g1.Temp1, new[] { _bnb }, cb, gx, gy));
                steps.Add(MakeStep(_shGamma1[2], g1.Temp1, g1.Temp0, new[] { _bnb }, cb, gx, gy));
                {
                    var srvs = new List<GpuTex>(6);
                    srvs.AddRange(g1.Temp0);
                    srvs.Add(j == 0 ? _black : pass.Gamma1[j - 1].Image);
                    srvs.Add(j == 0 ? _beta1.Images[5] : _beta1.Images[6 - j]);
                    steps.Add(MakeStep(_shGamma1[3], srvs.ToArray(), new[] { g1.Image }, new[] { _bnb, _eab }, cb, gx, gy));
                }

                if (j < 4) continue;
                int k = j - 4;
                var d0 = pass.Delta0[k];
                var d1 = pass.Delta1[k];
                var add0 = k == 0 ? _black : pass.Delta1[k - 1].Image0;
                var add1 = pass.Gamma1[j - 1].Image;

                // delta0：sets0=257（同 gamma0），sets1=258（多一个 additionalInput 生成 2 张 images1）
                {
                    var a1 = _alpha1[6 - j].Images;
                    int n = a1.Length, si = phase % n;
                    var prev = a1[(si + n - 1) % n];
                    var cur = a1[si];
                    var srvs0 = new List<GpuTex>(9);
                    srvs0.AddRange(prev);
                    srvs0.AddRange(cur);
                    srvs0.Add(add0);
                    steps.Add(MakeStep(_shGamma0, srvs0.ToArray(), d0.Images0, new[] { _bnw, _eab }, cb, gx, gy));
                    var srvs1 = new List<GpuTex>(10);
                    srvs1.AddRange(prev);
                    srvs1.AddRange(cur);
                    srvs1.Add(add1);
                    srvs1.Add(add0);
                    steps.Add(MakeStep(_shDelta0Set1, srvs1.ToArray(), d0.Images1, new[] { _bnw, _eab }, cb, gx, gy));
                }

                // delta1：263-266 处理 images0（3->2m 张），271-274 处理 images1（m 张）
                steps.Add(MakeStep(_shDelta1a[0], d0.Images0, d1.Temp0, new[] { _bnb }, cb, gx, gy));
                steps.Add(MakeStep(_shDelta1a[1], d1.Temp0, d1.Temp1, new[] { _bnb }, cb, gx, gy));
                steps.Add(MakeStep(_shDelta1a[2], d1.Temp1, d1.Temp0, new[] { _bnb }, cb, gx, gy));
                {
                    var srvs = new List<GpuTex>(2 * _m + 2);
                    srvs.AddRange(d1.Temp0);
                    srvs.Add(add0);
                    srvs.Add(_beta1.Images[6 - j]);
                    steps.Add(MakeStep(_shDelta1a[3], srvs.ToArray(), new[] { d1.Image0 }, new[] { _bnb, _eab }, cb, gx, gy));
                }
                // images1 那一支只用前 m 张 temp（参考实现 slice(0, m)），performance 档就少一张
                var t0 = First(d1.Temp0, _m);
                var t1 = First(d1.Temp1, _m);
                steps.Add(MakeStep(_shDelta1b[0], d0.Images1, t0, new[] { _bnb }, cb, gx, gy));
                steps.Add(MakeStep(_shDelta1b[1], t0, t1, new[] { _bnb }, cb, gx, gy));
                steps.Add(MakeStep(_shDelta1b[2], t1, t0, new[] { _bnb }, cb, gx, gy));
                {
                    var add2 = k == 0 ? _black : pass.Delta1[k - 1].Image1;
                    var srvs = new List<GpuTex>(_m + 1);
                    srvs.AddRange(t0);
                    srvs.Add(add2);
                    steps.Add(MakeStep(_shDelta1b[3], srvs.ToArray(), new[] { d1.Image1 }, new[] { _bnb, _eab }, cb, gx, gy));
                }
            }

            // generate（256）：(prev, cur) 或 (cur, prev) + gamma + 2 张 delta -> dest
            {
                var g1img = pass.Gamma1[6].Image;
                var d10 = pass.Delta1[2].Image0;
                var d11 = pass.Delta1[2].Image1;
                GpuTex[] srvs = (phase & 1) == 0
                    ? new[] { _source[1], _source[0], g1img, d10, d11 }
                    : new[] { _source[0], _source[1], g1img, d10, d11 };
                steps.Add(MakeStep(_shGenerate, srvs, new[] { _dest[pi] }, new[] { _bnb, _eab }, cb,
                    (Width + 15) >> 4, (Height + 15) >> 4));
            }
        }

        return steps.ToArray();
    }

    // ---- 工具 ----

    private static Step MakeStep(ID3D11ComputeShader shader, GpuTex[] srvs, GpuTex[] uavs,
        ID3D11SamplerState[] samplers, ID3D11Buffer cb, int gx, int gy)
        => new(shader, srvs, uavs, samplers, cb, Math.Max(1, gx), Math.Max(1, gy));

    private static int Shift(int v, int i) => Math.Max(1, v >> i);
    private static int Div8(int v) => Math.Max(1, (v + 7) >> 3);
    private static GpuTex[] First(GpuTex[] arr, int n)
    {
        if (n >= arr.Length) return arr;
        var r = new GpuTex[n];
        Array.Copy(arr, r, n);
        return r;
    }
    // mipmaps(255) 每线程写 2x2 个输出像素（32x32 线程组）
    private static int MipGroups(int v)
    {
        int threads = (v + 1) >> 1;
        return Math.Max(1, (threads + 31) >> 5);
    }

    private ID3D11ComputeShader LoadShader(Dictionary<uint, byte[]> res, uint id)
    {
        if (!res.TryGetValue(id, out var bytes) || bytes.Length < 4 ||
            bytes[0] != (byte)'D' || bytes[1] != (byte)'X' || bytes[2] != (byte)'B' || bytes[3] != (byte)'C')
            throw new InvalidOperationException($"Lossless DLL 里找不到 DXBC 着色器 {id}（版本不匹配或文件不对）");
        var cs = _device.CreateComputeShader(bytes);
        _owned.Add(cs);
        return cs;
    }

    private ID3D11SamplerState MakeSampler(TextureAddressMode address, Color4 border)
    {
        var desc = new SamplerDescription
        {
            Filter = Filter.MinMagMipLinear,
            AddressU = address,
            AddressV = address,
            AddressW = address,
            MipLODBias = 0f,
            MaxAnisotropy = 1,
            ComparisonFunc = ComparisonFunction.Never,
            BorderColor = border,
            MinLOD = 0f,
            MaxLOD = float.MaxValue,
        };
        var s = _device.CreateSamplerState(desc);
        _owned.Add(s);
        return s;
    }

    private ID3D11Buffer MakeConstantBuffer(int index, int total)
    {
        var buf = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<LsfgConstantBuffer>(),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
            StructureByteStride = 0,
        });
        _owned.Add(buf);
        var cb = new LsfgConstantBuffer
        {
            ResolutionInvScale = _flow,
            Timestamp = (float)(index + 1) / (float)(total + 1),
            UiThreshold = 0.5f,
        };
        var hr = _context.Map(buf, 0, MapMode.WriteDiscard, MapFlags.None, out var map);
        hr.CheckError();
        try
        {
            Marshal.StructureToPtr(cb, map.DataPointer, false);
        }
        finally
        {
            _context.Unmap(buf, 0);
        }
        return buf;
    }

    private GpuTex NewTex(int w, int h, Format format)
    {
        w = Math.Max(1, w);
        h = Math.Max(1, h);
        var desc = new Texture2DDescription
        {
            Width = (uint)w,
            Height = (uint)h,
            MipLevels = 1,
            ArraySize = 1,
            Format = format,
            SampleDescription = SampleDescription.Default,
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            CPUAccessFlags = CpuAccessFlags.None,
            MiscFlags = ResourceOptionFlags.None,
        };
        var tex = _device.CreateTexture2D(desc);
        var srv = _device.CreateShaderResourceView(tex);
        var uav = _device.CreateUnorderedAccessView(tex);
        _owned.Add(tex);
        _owned.Add(srv);
        _owned.Add(uav);
        return new GpuTex(tex, srv, uav, w, h);
    }

    private GpuTex[] NewTexs(int count, int w, int h, Format format)
    {
        var arr = new GpuTex[count];
        for (int i = 0; i < count; i++) arr[i] = NewTex(w, h, format);
        return arr;
    }

    public void Dispose()
    {
        for (int i = _owned.Count - 1; i >= 0; i--)
        {
            try { _owned[i].Dispose(); } catch { }
        }
        _owned.Clear();
    }
}
