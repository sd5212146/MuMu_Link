using System.Runtime.InteropServices;
using MuMuLink.Core.Media;
using MuMuLink.Core.Render.FrameGen;
using MuMuLink.Core.Render.Lsfg;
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

        // Frame generation path: already tone-mapped RGBA texture straight to the window (viewport handles scaling/borders)
        Texture2D  rgbTex : register(t0);
        float4 PSBlit(VSOut i) : SV_TARGET
        {
            return float4(rgbTex.Sample(smp, i.uv).rgb, 1.0);
        }

        // ---------- FSR 1.0 (EASU + RCAS) super resolution ----------
        // Port of AMD FidelityFX FSR 1 (MIT license): EASU edge-adaptive spatial upscaling, then RCAS
        // contrast-adaptive sharpening. Pure shader math, no vendor specific hardware needed.
        // The reference uses gather4; here each of the 12 taps is fetched with an exact texel sample.
        cbuffer FsrParams : register(b1)
        {
            float2 fsrSrc;     // input texture size
            float2 fsrDst;     // output (viewport) size
            float  rcasSharp;  // RCAS sharpness: exp2(-stops), 1.0 = strongest
            float  fsrPad0;
            float  fsrPad1;
            float  fsrPad2;
        };

        Texture2D fsrSrcTex : register(t0);
        Texture2D fsrUpTex  : register(t0);

        float3 EasuSample(int2 px)
        {
            return fsrSrcTex.SampleLevel(smp, (float2(px) + 0.5) / fsrSrc, 0).rgb;
        }

        void EasuTap(inout float3 aC, inout float aW, float2 off, float2 dir, float2 len,
                     float lob, float clp, float3 c)
        {
            float2 v;
            v.x = off.x * dir.x + off.y * dir.y;
            v.y = off.x * (-dir.y) + off.y * dir.x;
            v *= len;
            float d2 = dot(v, v);
            d2 = min(d2, clp);
            float wB = (2.0 / 5.0) * d2 - 1.0;
            float wA = lob * d2 - 1.0;
            wB *= wB;
            wA *= wA;
            wB = (25.0 / 16.0) * wB - (25.0 / 16.0 - 1.0);
            float w = wB * wA;
            aC += c * w;
            aW += w;
        }

        void EasuSet(inout float2 dir, inout float len, float2 pp, float biS, float biT, float biU, float biV,
                     float lA, float lB, float lC, float lD, float lE)
        {
            float w = 0.0;
            if (biS > 0.5) w = (1.0 - pp.x) * (1.0 - pp.y);
            if (biT > 0.5) w = pp.x * (1.0 - pp.y);
            if (biU > 0.5) w = (1.0 - pp.x) * pp.y;
            if (biV > 0.5) w = pp.x * pp.y;
            float dc = lD - lC;
            float cb = lC - lB;
            float lenX = max(abs(dc), abs(cb));
            float dirX = lD - lB;
            dir.x += dirX * w;
            float rX = saturate(abs(dirX) / max(lenX, 1e-6));
            len += rX * rX * w;
            float ec = lE - lC;
            float ca = lC - lA;
            float lenY = max(abs(ec), abs(ca));
            float dirY = lE - lA;
            dir.y += dirY * w;
            float rY = saturate(abs(dirY) / max(lenY, 1e-6));
            len += rY * rY * w;
        }

        float4 PSEasu(VSOut i) : SV_TARGET
        {
            float2 pp = i.uv * fsrSrc - 0.5;
            float2 fp = floor(pp);
            pp -= fp;
            int2 p = int2(fp);

            float3 tb = EasuSample(p + int2( 0, -1));
            float3 tc = EasuSample(p + int2( 1, -1));
            float3 te = EasuSample(p + int2(-1,  0));
            float3 tf = EasuSample(p + int2( 0,  0));
            float3 tg = EasuSample(p + int2( 1,  0));
            float3 th2 = EasuSample(p + int2( 2,  0));
            float3 ti = EasuSample(p + int2(-1,  1));
            float3 tj = EasuSample(p + int2( 0,  1));
            float3 tk = EasuSample(p + int2( 1,  1));
            float3 tl = EasuSample(p + int2( 2,  1));
            float3 tn = EasuSample(p + int2( 0,  2));
            float3 to = EasuSample(p + int2( 1,  2));

            float bL = tb.b * 0.5 + (tb.r * 0.5 + tb.g);
            float cL = tc.b * 0.5 + (tc.r * 0.5 + tc.g);
            float eL = te.b * 0.5 + (te.r * 0.5 + te.g);
            float fL = tf.b * 0.5 + (tf.r * 0.5 + tf.g);
            float gL = tg.b * 0.5 + (tg.r * 0.5 + tg.g);
            float hL = th2.b * 0.5 + (th2.r * 0.5 + th2.g);
            float iL = ti.b * 0.5 + (ti.r * 0.5 + ti.g);
            float jL = tj.b * 0.5 + (tj.r * 0.5 + tj.g);
            float kL = tk.b * 0.5 + (tk.r * 0.5 + tk.g);
            float lL = tl.b * 0.5 + (tl.r * 0.5 + tl.g);
            float nL = tn.b * 0.5 + (tn.r * 0.5 + tn.g);
            float oL = to.b * 0.5 + (to.r * 0.5 + to.g);

            float2 dir = float2(0.0, 0.0);
            float len = 0.0;
            EasuSet(dir, len, pp, 1.0, 0.0, 0.0, 0.0, bL, eL, fL, gL, jL);
            EasuSet(dir, len, pp, 0.0, 1.0, 0.0, 0.0, cL, fL, gL, hL, kL);
            EasuSet(dir, len, pp, 0.0, 0.0, 1.0, 0.0, fL, iL, jL, kL, nL);
            EasuSet(dir, len, pp, 0.0, 0.0, 0.0, 1.0, gL, jL, kL, lL, oL);

            float2 dir2 = dir * dir;
            float dirR = dir2.x + dir2.y;
            bool zro = dirR < (1.0 / 32768.0);
            float invR = zro ? 1.0 : rsqrt(dirR);
            dir.x = zro ? 1.0 : dir.x;
            dir *= invR;

            len = len * 0.5;
            len *= len;
            float stretch = dot(dir, dir) * rcp(max(abs(dir.x), abs(dir.y)));
            float2 len2 = float2(1.0 + (stretch - 1.0) * len, 1.0 - 0.5 * len);
            float lob = 0.5 + (0.25 - 0.04 - 0.5) * len;
            float clp = rcp(lob);

            float3 min4 = min(min(tf, tg), min(tj, tk));
            float3 max4 = max(max(tf, tg), max(tj, tk));

            float3 aC = float3(0.0, 0.0, 0.0);
            float aW = 0.0;
            EasuTap(aC, aW, float2( 0.0, -1.0) - pp, dir, len2, lob, clp, tb);
            EasuTap(aC, aW, float2( 1.0, -1.0) - pp, dir, len2, lob, clp, tc);
            EasuTap(aC, aW, float2(-1.0,  1.0) - pp, dir, len2, lob, clp, ti);
            EasuTap(aC, aW, float2( 0.0,  1.0) - pp, dir, len2, lob, clp, tj);
            EasuTap(aC, aW, float2( 0.0,  0.0) - pp, dir, len2, lob, clp, tf);
            EasuTap(aC, aW, float2(-1.0,  0.0) - pp, dir, len2, lob, clp, te);
            EasuTap(aC, aW, float2( 1.0,  1.0) - pp, dir, len2, lob, clp, tk);
            EasuTap(aC, aW, float2( 2.0,  1.0) - pp, dir, len2, lob, clp, tl);
            EasuTap(aC, aW, float2( 2.0,  0.0) - pp, dir, len2, lob, clp, th2);
            EasuTap(aC, aW, float2( 1.0,  0.0) - pp, dir, len2, lob, clp, tg);
            EasuTap(aC, aW, float2( 1.0,  2.0) - pp, dir, len2, lob, clp, to);
            EasuTap(aC, aW, float2( 0.0,  2.0) - pp, dir, len2, lob, clp, tn);

            float3 pix = min(max4, max(min4, aC / aW));
            return float4(pix, 1.0);
        }

        float3 RcasLoad(int2 p, int2 maxp)
        {
            int2 q = clamp(p, int2(0, 0), maxp);
            return fsrUpTex.Load(int3(q, 0)).rgb;
        }

        float4 PSRcas(VSOut i) : SV_TARGET
        {
            int2 maxp = int2(fsrDst) - 1;
            int2 p = clamp(int2(floor(i.uv * fsrDst)), int2(0, 0), maxp);
            float3 b = RcasLoad(p + int2( 0, -1), maxp);
            float3 d = RcasLoad(p + int2(-1,  0), maxp);
            float3 e = RcasLoad(p, maxp);
            float3 f = RcasLoad(p + int2( 1,  0), maxp);
            float3 h = RcasLoad(p + int2( 0,  1), maxp);

            float bL = b.b * 0.5 + (b.r * 0.5 + b.g);
            float dL = d.b * 0.5 + (d.r * 0.5 + d.g);
            float eL = e.b * 0.5 + (e.r * 0.5 + e.g);
            float fL = f.b * 0.5 + (f.r * 0.5 + f.g);
            float hL = h.b * 0.5 + (h.r * 0.5 + h.g);

            float nz = 0.25 * bL + 0.25 * dL + 0.25 * fL + 0.25 * hL - eL;
            float nzMax = max(max(max(bL, dL), max(eL, fL)), hL);
            float nzMin = min(min(min(bL, dL), min(eL, fL)), hL);
            nz = saturate(abs(nz) / max(nzMax - nzMin, 1e-6));
            nz = -0.5 * nz + 1.0;

            float mn4R = min(min(b.r, d.r), min(f.r, h.r));
            float mn4G = min(min(b.g, d.g), min(f.g, h.g));
            float mn4B = min(min(b.b, d.b), min(f.b, h.b));
            float mx4R = max(max(b.r, d.r), max(f.r, h.r));
            float mx4G = max(max(b.g, d.g), max(f.g, h.g));
            float mx4B = max(max(b.b, d.b), max(f.b, h.b));

            float hitMinR = min(mn4R, e.r) / max(4.0 * mx4R, 1e-5);
            float hitMinG = min(mn4G, e.g) / max(4.0 * mx4G, 1e-5);
            float hitMinB = min(mn4B, e.b) / max(4.0 * mx4B, 1e-5);
            float hitMaxR = (1.0 - max(mx4R, e.r)) / min(4.0 * mn4R - 4.0, -1e-5);
            float hitMaxG = (1.0 - max(mx4G, e.g)) / min(4.0 * mn4G - 4.0, -1e-5);
            float hitMaxB = (1.0 - max(mx4B, e.b)) / min(4.0 * mn4B - 4.0, -1e-5);
            float lobeR = max(-hitMinR, hitMaxR);
            float lobeG = max(-hitMinG, hitMaxG);
            float lobeB = max(-hitMinB, hitMaxB);
            float lobe = max(-0.1875, min(max(max(lobeR, lobeG), lobeB), 0.0)) * rcasSharp;
            lobe *= nz;

            float rcpL = 1.0 / (4.0 * lobe + 1.0);
            float3 pix = (lobe * (b + d + h + f) + e) * rcpL;
            return float4(saturate(pix), 1.0);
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

    [StructLayout(LayoutKind.Sequential)]
    private struct FsrParams
    {
        public float SrcW;
        public float SrcH;
        public float DstW;
        public float DstH;
        public float RcasSharp;
        public float Pad0;
        public float Pad1;
        public float Pad2;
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
    private readonly ID3D11PixelShader _blitPs;
    private readonly ID3D11PixelShader _easuPs;
    private readonly ID3D11PixelShader _rcasPs;
    private readonly ID3D11Buffer _cb;
    private readonly ID3D11Buffer _fsrCb;
    private readonly ID3D11SamplerState _sampler;
    private int _texW, _texH;
    private int _outW, _outH;
    private long _lastVpLogTs;

    // ---- LSFG 补帧（在 PC 上生成中间帧）----
    // NV12 先着色进这张全尺寸 RGBA 离屏纹理，再喂给 LsfgGenerator，呈现时 blit 出来。
    private ID3D11Texture2D? _srcRgba;
    private ID3D11RenderTargetView? _srcRgbaRtv;
    private ID3D11ShaderResourceView? _srcRgbaSrv;
    private IFrameGenerator? _lsfg;
    private ID3D11ShaderResourceView[]? _lsfgDests;
    private int _lsfgW, _lsfgH;
    private string? _lsfgLoadedDll;
    private int _lsfgLoadedFrames;
    private string _lsfgLoadedMode = "";
    private int _lsfgLoadedFlow;
    private bool _lsfgLoadedPerf;
    private volatile bool _lsfgEnabled;
    private volatile string _lsfgMode = "lossless";
    private volatile string? _lsfgDllPath;
    private volatile int _lsfgFrames = 1;
    private volatile int _lsfgTargetFps;
    private volatile int _lsfgFlowScale = 2;
    private volatile bool _lsfgPerf;
    private double _lsfgDebt;
    private bool _lsfgInitFailed;
    private volatile string? _lsfgError;
    private long _outputPresents;
    private long _lastLsfgFrameTs;
    // 分段计时：gen = 源帧着色 + 补帧命令提交（CPU 段，GPU 仍在异步跑）；
    // hold = 真帧上屏前被中间帧 pacing 压住的总时长，这才是补帧新增的画面延迟。
    private double _lsfgGenEwma;
    private double _lsfgHoldEwma;
    private int _lsfgLastN;
    // 屏幕刷新周期（毫秒）；0 = 未探测到。补帧倍率与 pacing 间隔都要按它对齐，否则会被合成器合并。
    private double _refreshMs;
    private long _refreshProbeTs;
    /// <summary>源帧间隔超过此值（毫秒，≈ 低于 12fps）判定为“太慢/静止”，跳过插帧只出真帧，避免桌面 0~10 帧时补帧花屏。</summary>
    private const double LsfgMaxGapMs = 80.0;

    // ---- 超分辨率（FSR 1.0：EASU 放大 + RCAS 锐化）----
    // 源帧先画到 _srcRgba（源分辨率 RGBA），EASU 放到 _upTex（视口整数尺寸），RCAS 再写回交换链视口。
    private ID3D11Texture2D? _upTex;
    private ID3D11RenderTargetView? _upRtv;
    private ID3D11ShaderResourceView? _upSrv;
    private int _upW, _upH;
    private int _rgbaW, _rgbaH;
    private volatile bool _upscaleEnabled;
    private volatile float _fsrSharp = 0.2f;

    public bool VSync { get; set; }
    public bool AllowTearing { get; set; } = true;
    public int ColorMode { get; set; } = 1;
    public float Brightness { get; set; }
    public float Contrast { get; set; } = 1f;
    public float Saturation { get; set; } = 1f;
    /// <summary>亮度高频补偿 0..1。源只有 960x640，拉到 2.5K 屏上双线性放大必然发虚，靠它救观感。</summary>
    public float Sharpen { get; set; }
    /// <summary>超分锐化强度 0..1（独立于 Sharpen）：映射成 RCAS stops = 2×值，0.2 ≈ 0.4（默认接近原观感）。</summary>
    public float FsrSharpness
    {
        get => _fsrSharp;
        set => _fsrSharp = Math.Clamp(value, 0f, 1f);
    }
    /// <summary>显示模式：0=保持比例（有黑边） 1=铺满窗口（会拉伸） 2=1:1 像素（最清晰，可能超出窗口）。</summary>
    public int ScaleMode { get; set; }
    /// <summary>兼容旧接口：true=保持比例，false=铺满。</summary>
    public bool FitToWindow { get => ScaleMode == 0; set => ScaleMode = value ? 0 : 1; }

    public string AdapterName { get; }

    /// <summary>是否开启 LSFG 补帧（默认关）。</summary>
    public bool LsfgEnabled
    {
        get => _lsfgEnabled;
        set
        {
            if (value == _lsfgEnabled) return;
            _lsfgEnabled = value;
            _lsfgInitFailed = false;
            _lsfgError = null;
            _lastLsfgFrameTs = 0;
            Logger.I(value ? "LSFG 补帧: 开" : "LSFG 补帧: 关");
        }
    }

    /// <summary>Lossless.dll 路径（用户自备，不随程序分发）。</summary>
    public string? LsfgDllPath
    {
        get => _lsfgDllPath;
        set
        {
            if (value == _lsfgDllPath) return;
            _lsfgDllPath = value;
            _lsfgInitFailed = false;
        }
    }

    /// <summary>补帧方案："lossless"=小黄鸭（执行用户自备的 Lossless.dll）/ "builtin"=内置光流补帧（不用任何 DLL）/ "blend"=帧混合（不算运动，零开销、不会破面但有重影）。</summary>
    public string LsfgMode
    {
        get => _lsfgMode;
        set
        {
            string v = value is "builtin" or "blend" ? value : "lossless";
            if (v == _lsfgMode) return;
            _lsfgMode = v;
            _lsfgInitFailed = false;
            _lsfgError = null;
            Logger.I(v switch
            {
                "builtin" => "补帧方案: 内置光流（不用小黄鸭）",
                "blend" => "补帧方案: 帧混合（不算运动）",
                _ => "补帧方案: 小黄鸭（Lossless.dll）",
            });
        }
    }

    /// <summary>每个源帧生成几张中间帧（1=2x，2=3x，3=4x）。</summary>
    public int LsfgGeneratedFrames
    {
        get => _lsfgFrames;
        set
        {
            int v = Math.Clamp(value, 1, 3);
            if (v == _lsfgFrames) return;
            _lsfgFrames = v;
            _lsfgInitFailed = false;
        }
    }

    /// <summary>补帧目标帧率上限：0=无上限（按倍率），60/90/120 等表示尽量补到目标就不再往上补。</summary>
    public int LsfgTargetFps
    {
        get => _lsfgTargetFps;
        set
        {
            int v = value <= 0 ? 0 : Math.Clamp(value, 30, 240);
            if (v == _lsfgTargetFps) return;
            _lsfgTargetFps = v;
            _lsfgDebt = 0;
            Logger.I(v > 0 ? $"LSFG 补帧目标: {v} 帧" : "LSFG 补帧目标: 无上限（按倍率）");
        }
    }

    /// <summary>
    /// 内置补帧的光流精度（仅对 builtin 方案有效）：4=标准（一个运动矢量管原画面 4x4 像素），
    /// 2=精细（2x2，马赛克格子更细，但计算量约 6 倍）。改值会重建补帧管线（丢一次历史帧）。
    /// </summary>
    public int LsfgFlowScale
    {
        get => _lsfgFlowScale;
        set
        {
            int v = value == 2 ? 2 : 4;
            if (v == _lsfgFlowScale) return;
            _lsfgFlowScale = v;
            _lsfgInitFailed = false;
            Logger.I(v == 2 ? "内置补帧光流精度: 精细（1/2）" : "内置补帧光流精度: 标准（1/4）");
        }
    }

    /// <summary>
    /// 小黄鸭（Lossless）performance 档：着色器换成廉价变体、中间图数量减半，
    /// GPU 占用与补帧新增延迟都明显下降，代价是快速运动时多一点破碎。内置方案忽略此项。
    /// </summary>
    public bool LsfgPerformance
    {
        get => _lsfgPerf;
        set
        {
            if (value == _lsfgPerf) return;
            _lsfgPerf = value;
            _lsfgInitFailed = false;
            Logger.I(value ? "小黄鸭补帧: 性能档" : "小黄鸭补帧: 画质档");
        }
    }

    /// <summary>已 Present 到窗口的输出帧数（补帧开启时是真帧的 2~4 倍）。</summary>
    public long OutputPresents => Interlocked.Read(ref _outputPresents);

    /// <summary>补帧管线是否真的在跑（已开启、DLL 已加载、着色器已建好）。</summary>
    public bool LsfgActive => _lsfgEnabled && _lsfg != null;

    /// <summary>补帧没起来的原因（供界面显示）；正常时为 null。</summary>
    public string? LsfgError => _lsfgError;

    /// <summary>补帧的 CPU 提交耗时（EWMA，毫秒）。不含 GPU 实际计算，只反映命令排队。</summary>
    public double LsfgGenMs => _lsfgGenEwma;
    /// <summary>真帧被中间帧 pacing 压住的时长（EWMA，毫秒）≈ 补帧新增的画面延迟。</summary>
    public double LsfgHoldMs => _lsfgHoldEwma;
    /// <summary>最近一个源帧实际补了几张中间帧（受目标帧率与屏幕刷新率封顶后的结果）。</summary>
    public int LsfgLastN => _lsfgLastN;
    /// <summary>窗口所在显示器的刷新周期（毫秒），0 = 未知。</summary>
    public double RefreshMs => _refreshMs;

    /// <summary>超分辨率（FSR 1.0：EASU 边缘自适应放大 + RCAS 锐化），把低分辨率源帧放大到窗口视口尺寸。</summary>
    public bool UpscaleEnabled
    {
        get => _upscaleEnabled;
        set
        {
            if (value == _upscaleEnabled) return;
            _upscaleEnabled = value;
            Logger.I(value ? "超分辨率(FSR): 开" : "超分辨率(FSR): 关");
        }
    }

    /// <summary>超分辨率开关是否生效（开启即生效，是否真的放大取决于视口是否大于源）。</summary>
    public bool UpscaleActive => _upscaleEnabled;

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
            bufferCount: SwapBufferCount,
            scaling: Scaling.Stretch,
            swapEffect: SwapEffect.FlipDiscard,
            alphaMode: AlphaMode.Ignore,
            flags: AllowTearing ? SwapChainFlags.AllowTearing : SwapChainFlags.None);

        _swapChain = dxgiFactory.CreateSwapChainForHwnd(_device, hwnd, desc, null, null);
        SetLowFrameLatency();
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
        var blitBlob = Compiler.Compile(ShaderSource, "PSBlit", "mumulink.hlsl", "ps_5_0");
        _vs = _device.CreateVertexShader(vsBlob.Span);
        _ps = _device.CreatePixelShader(psBlob.Span);
        _blitPs = _device.CreatePixelShader(blitBlob.Span);
        var easuBlob = Compiler.Compile(ShaderSource, "PSEasu", "mumulink.hlsl", "ps_5_0");
        var rcasBlob = Compiler.Compile(ShaderSource, "PSRcas", "mumulink.hlsl", "ps_5_0");
        _easuPs = _device.CreatePixelShader(easuBlob.Span);
        _rcasPs = _device.CreatePixelShader(rcasBlob.Span);

        _cb = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<ShaderParams>(),
            Usage = ResourceUsage.Dynamic,
            BindFlags = BindFlags.ConstantBuffer,
            CPUAccessFlags = CpuAccessFlags.Write,
            MiscFlags = ResourceOptionFlags.None,
            StructureByteStride = 0,
        });

        _fsrCb = _device.CreateBuffer(new BufferDescription
        {
            ByteWidth = (uint)Marshal.SizeOf<FsrParams>(),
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

    /// <summary>
    /// Flip 模型下 2 张缓冲就是最低延迟配置（Intel/MS 官方示例同值）：多出的缓冲只是在队里
    /// 排队，让画面晚一帧显示。ResizeBuffers 必须与创建时同值，所以统一走常量。
    /// </summary>
    private const uint SwapBufferCount = 2;

    /// <summary>把 DXGI 的 CPU 预排队列限到 1 帧，避免 Present 早早返回、真帧却在驱动队列里多等一两帧。</summary>
    private void SetLowFrameLatency()
    {
        try
        {
            using var chain2 = _swapChain.QueryInterface<IDXGISwapChain2>();
            if (chain2 == null) return;
            chain2.MaximumFrameLatency = 1;
        }
        catch (Exception e)
        {
            // DXGI 1.2 以下没有这个接口，没设成也不影响功能
            Logger.D("帧延迟上限不支持: " + e.Message);
        }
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
        var hr = _swapChain.ResizeBuffers(SwapBufferCount, (uint)_outW, (uint)_outH, Format.Unknown,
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
        var hr = _swapChain.ResizeBuffers(SwapBufferCount, (uint)width, (uint)height, Format.Unknown, ChainFlags);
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

        long nowTs = System.Diagnostics.Stopwatch.GetTimestamp();
        if ((nowTs - _lastVpLogTs) * 1000.0 / System.Diagnostics.Stopwatch.Frequency > 2000)
        {
            _lastVpLogTs = nowTs;
            var (dvx, dvy, dvw, dvh) = ComputeViewport(frame.Width, frame.Height);
            Logger.D($"viewport {dvx:F0},{dvy:F0} {dvw:F0}x{dvh:F0} / 窗口 {_outW}x{_outH} 源 {frame.Width}x{frame.Height}");
        }

        // 补帧开启：先存一张 RGBA 好喂给 LSFG，再按「中间帧 → 真帧」输出
        if (EnsureLsfg(frame.Width, frame.Height))
        {
            RenderLsfg(frame);
            return;
        }

        // 超分辨率：视口比源大时走 FSR（EASU 放大 + RCAS 锐化），否则保持原路径
        if (_upscaleEnabled && NeedsUpscale(frame.Width, frame.Height))
        {
            RenderFsr(frame);
            return;
        }

        // 目标矩形：保持宽高比居中
        var (vx, vy, vw, vh) = ComputeViewport(frame.Width, frame.Height);
        _context.OMSetRenderTargets(_rtv, null);
        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 1f));
        _context.RSSetViewports(new[] { new Viewport(vx, vy, vw, vh, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_ps);
        _context.PSSetShaderResources(0, new[] { _srvY!, _srvUV! });
        _context.PSSetSamplers(0, new[] { _sampler });
        SetColorParams(Sharpen);
        _context.Draw(3, 0);
        PresentSwapChain();
    }

    private unsafe void SetColorParams(float sharpen)
    {
        var p = new ShaderParams
        {
            ColorMode = ColorMode,
            Brightness = Brightness,
            Contrast = Contrast,
            Saturation = Saturation,
            Sharpen = Math.Clamp(sharpen, 0f, 1f),
            TexelX = _texW > 0 ? 1f / _texW : 0f,
            TexelY = _texH > 0 ? 1f / _texH : 0f,
        };
        var mapResult = _context.Map(_cb, 0, MapMode.WriteDiscard, MapFlags.None, out MappedSubresource map);
        mapResult.CheckError();
        *(ShaderParams*)map.DataPointer = p;
        _context.Unmap(_cb, 0);
        _context.PSSetConstantBuffers(0, new[] { _cb });
    }

    private void PresentSwapChain()
    {
        uint interval = VSync ? 1u : 0u;
        var presentFlags = (!VSync && AllowTearing) ? PresentFlags.AllowTearing : PresentFlags.None;
        var hr = _swapChain.Present(interval, presentFlags);
        if (hr.Failure) Logger.W("Present 失败: " + hr.Code);
        Interlocked.Increment(ref _outputPresents);
    }

    /// <summary>视口是否比源画面大（只有放大才需要超分辨率；1:1 或窗口比源小时没必要）。</summary>
    private bool NeedsUpscale(int srcW, int srcH)
    {
        var (_, _, vw, vh) = ComputeViewport(srcW, srcH);
        return vw > srcW + 0.5f || vh > srcH + 0.5f;
    }

    /// <summary>RCAS 锐度（stops 0..2）：超分独立锐化滑块，0..1 映射成 stops = 2×值（0 → 不锐化，0.5 → 1.0，1 → 2.0 很强）。</summary>
    private float RcasSharpness => Math.Clamp(_fsrSharp, 0f, 1f) * 2f;

    private unsafe void SetFsrParams(float srcW, float srcH, float dstW, float dstH, float sharp)
    {
        var p = new FsrParams
        {
            SrcW = srcW,
            SrcH = srcH,
            DstW = dstW,
            DstH = dstH,
            RcasSharp = sharp,
        };
        var mapResult = _context.Map(_fsrCb, 0, MapMode.WriteDiscard, MapFlags.None, out MappedSubresource map);
        mapResult.CheckError();
        *(FsrParams*)map.DataPointer = p;
        _context.Unmap(_fsrCb, 0);
        _context.PSSetConstantBuffers(1, new[] { _fsrCb });
    }

    /// <summary>确保源分辨率 RGBA 离屏纹理存在（补帧和超分共用）。</summary>
    private void EnsureSrcRgba(int w, int h)
    {
        if (_srcRgba != null && _rgbaW == w && _rgbaH == h) return;

        _srcRgbaRtv?.Dispose(); _srcRgbaRtv = null;
        _srcRgbaSrv?.Dispose(); _srcRgbaSrv = null;
        _srcRgba?.Dispose(); _srcRgba = null;

        _srcRgba = _device.CreateTexture2D(new Texture2DDescription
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
        _srcRgbaRtv = _device.CreateRenderTargetView(_srcRgba);
        _srcRgbaSrv = _device.CreateShaderResourceView(_srcRgba);
        _rgbaW = w;
        _rgbaH = h;
    }

    /// <summary>确保放大后的离屏纹理（视口整数尺寸）存在。</summary>
    private void EnsureUpscaled(int w, int h)
    {
        if (_upTex != null && _upW == w && _upH == h) return;

        _upRtv?.Dispose(); _upRtv = null;
        _upSrv?.Dispose(); _upSrv = null;
        _upTex?.Dispose(); _upTex = null;

        _upTex = _device.CreateTexture2D(new Texture2DDescription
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
        _upRtv = _device.CreateRenderTargetView(_upTex);
        _upSrv = _device.CreateShaderResourceView(_upTex);
        _upW = w;
        _upH = h;
        Logger.I($"超分辨率(FSR) 目标: {w}x{h}");
    }

    /// <summary>NV12 → RGBA 源分辨率离屏（调色在这一遍做完；FSR 模式下锐化交给 RCAS，这里传 0）。</summary>
    private void RenderToSrcRgba(int w, int h, float sharpen)
    {
        _context.OMSetRenderTargets(_srcRgbaRtv, null);
        _context.RSSetViewports(new[] { new Viewport(0, 0, w, h, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_ps);
        _context.PSSetShaderResources(0, new[] { _srvY!, _srvUV! });
        _context.PSSetSamplers(0, new[] { _sampler });
        SetColorParams(sharpen);
        _context.Draw(3, 0);
    }

    /// <summary>EASU：把 srv（srcWxsrcH）放大到 _upTex（dstWxdstH）。</summary>
    private void DrawEasu(ID3D11ShaderResourceView srv, int srcW, int srcH, int dstW, int dstH, float sharp)
    {
        // 上一帧 RCAS 把 _upSrv 留在 t0，不解绑会和 _upRtv 同纹理撞车
        _context.PSSetShaderResources(0, new ID3D11ShaderResourceView[] { null! });
        _context.OMSetRenderTargets(_upRtv, null);
        _context.RSSetViewports(new[] { new Viewport(0, 0, dstW, dstH, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_easuPs);
        _context.PSSetShaderResources(0, new[] { srv });
        _context.PSSetSamplers(0, new[] { _sampler });
        SetFsrParams(srcW, srcH, dstW, dstH, sharp);
        _context.Draw(3, 0);
    }

    /// <summary>
    /// 补帧生成帧专用的廉价超分：EASU 直接写后台缓冲，省掉 RCAS 那一遍全屏 pass。
    /// 代价是生成帧比真帧稍软（交替会有轻微锐度闪烁），换来更低的 GPU 占用与呈现延迟。
    /// </summary>
    private void DrawEasuToBackbuffer(ID3D11ShaderResourceView srv, int srcW, int srcH,
        int vx, int vy, int dstW, int dstH, float sharp)
    {
        _context.PSSetShaderResources(0, new ID3D11ShaderResourceView[] { null! });
        _context.OMSetRenderTargets(_rtv, null);
        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 1f));
        _context.RSSetViewports(new[] { new Viewport(vx, vy, dstW, dstH, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_easuPs);
        _context.PSSetShaderResources(0, new[] { srv });
        _context.PSSetSamplers(0, new[] { _sampler });
        SetFsrParams(srcW, srcH, dstW, dstH, sharp);
        _context.Draw(3, 0);
    }

    /// <summary>RCAS：把 _upTex 锐化后 1:1 写到交换链视口 (vx, vy, dstW, dstH) 并 Present。</summary>
    private void DrawRcas(int vx, int vy, int dstW, int dstH, float sharp)
    {
        _context.OMSetRenderTargets(_rtv, null);
        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 1f));
        _context.RSSetViewports(new[] { new Viewport(vx, vy, dstW, dstH, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_rcasPs);
        _context.PSSetShaderResources(0, new[] { _upSrv! });
        _context.PSSetSamplers(0, new[] { _sampler });
        SetFsrParams(dstW, dstH, dstW, dstH, sharp);
        _context.Draw(3, 0);
        PresentSwapChain();
    }

    /// <summary>超分辨率路径：NV12 → 源分辨率 RGBA → EASU 放大 → RCAS 锐化 → 视口。</summary>
    private void RenderFsr(in RawFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        var (vx, vy, vw, vh) = ComputeViewport(w, h);
        int dstW = Math.Max(1, (int)MathF.Round(vw));
        int dstH = Math.Max(1, (int)MathF.Round(vh));
        float sharp = RcasSharpness;

        EnsureSrcRgba(w, h);
        EnsureUpscaled(dstW, dstH);
        RenderToSrcRgba(w, h, 0f);
        DrawEasu(_srcRgbaSrv!, w, h, dstW, dstH, sharp);
        DrawRcas((int)MathF.Round(vx), (int)MathF.Round(vy), dstW, dstH, sharp);
    }

    /// <summary>
    /// 确保补帧资源就绪（全尺寸 RGBA 离屏纹理 + LsfgGenerator）。
    /// 失败只报一次错并回落普通显示，不影响投屏。
    /// </summary>
    private bool EnsureLsfg(int w, int h)
    {
        if (!_lsfgEnabled || _lsfgInitFailed) return false;
        string mode = _lsfgMode;
        string? dll = _lsfgDllPath;
        if (mode == "lossless" && (string.IsNullOrWhiteSpace(dll) || !File.Exists(dll)))
        {
            Logger.W("LSFG 补帧已开启但找不到 Lossless.dll: " + (dll ?? "(未设置)"));
            _lsfgInitFailed = true;
            _lsfgError = "找不到 Lossless.dll";
            return false;
        }

        string? keyDll = mode == "lossless" ? dll : null;
        int frames = _lsfgFrames;
        // 光流精度只对内置光流方案有意义，其他方案记 0，免得切方案时白重建一次
        int flow = mode == "builtin" ? _lsfgFlowScale : 0;
        // 反之 performance 档只有小黄鸭实现（其他方案没这个变体）
        bool perf = mode == "lossless" && _lsfgPerf;
        if (_lsfg != null && _srcRgba != null && _lsfgW == w && _lsfgH == h &&
            _lsfgLoadedDll == keyDll && _lsfgLoadedFrames == frames && _lsfgLoadedMode == mode &&
            _lsfgLoadedFlow == flow && _lsfgLoadedPerf == perf)
            return true;

        try
        {
            ReleaseLsfg();
            EnsureSrcRgba(w, h);

            IFrameGenerator gen = mode switch
            {
                "builtin" => new BuiltInFrameGen(_device, _context, w, h, frames, flow),
                "blend" => new BlendFrameGen(_device, _context, w, h, frames),
                _ => new LsfgGenerator(_device, _context, w, h, dll!, new LsfgOptions
                {
                    GeneratedFrames = frames,
                    Quality = perf ? LsfgQuality.Performance : LsfgQuality.Quality,
                }),
            };
            var dests = new ID3D11ShaderResourceView[gen.GeneratedFrames];
            for (int i = 0; i < dests.Length; i++)
                dests[i] = _device.CreateShaderResourceView(gen.GetGeneratedTexture(i));

            _lsfg = gen;
            _lsfgDests = dests;
            _lsfgW = w;
            _lsfgH = h;
            _lsfgLoadedDll = keyDll;
            _lsfgLoadedFrames = frames;
            _lsfgLoadedMode = mode;
            _lsfgLoadedFlow = flow;
            _lsfgLoadedPerf = perf;
            _lastLsfgFrameTs = 0;
            _lsfgError = null;
            Logger.I(mode switch
            {
                "builtin" => $"内置补帧就绪: {w}x{h} x{frames + 1}（光流 + 插帧，不用小黄鸭）",
                "blend" => $"帧混合补帧就绪: {w}x{h} x{frames + 1}（不算运动，不会破面）",
                _ => $"LSFG 补帧就绪: {w}x{h} x{frames + 1} ({Path.GetFileName(dll!)}, {(perf ? "性能" : "画质")})",
            });
            return true;
        }
        catch (Exception e)
        {
            Logger.E("LSFG 补帧初始化失败，改用普通显示", e);
            _lsfgInitFailed = true;
            _lsfgError = e.Message;
            ReleaseLsfg();
            return false;
        }
    }

    private void ReleaseLsfg()
    {
        if (_lsfgDests != null)
        {
            foreach (var s in _lsfgDests) s?.Dispose();
            _lsfgDests = null;
        }
        _lsfg?.Dispose();
        _lsfg = null;
        _lsfgW = _lsfgH = 0;
        _lsfgLoadedDll = null;
        _lsfgLoadedFrames = 0;
        _lsfgLoadedMode = "";
        _lsfgLoadedFlow = 0;
        _lsfgLoadedPerf = false;
        _lsfgDebt = 0;
    }

    /// <summary>
    /// 补帧路径：NV12 先着色成全尺寸 RGBA（调色/锐化在这一遍做完）→ LSFG 生成中间帧 →
    /// 按「中间帧 → 真帧」顺序各 Present 一次，相邻间隔取源帧间隔的 1/(n+1)，
    /// 让输出帧率真的翻倍（否则两次 Present 挤在一起会被桌面合成器合并掉一帧）。
    /// </summary>
    private unsafe void RenderLsfg(in RawFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        // 超分叠加：放大交给 FSR 时源帧不再提前做 unsharp，避免锐化两次
        bool fsr = _upscaleEnabled && NeedsUpscale(w, h);
        long freq = System.Diagnostics.Stopwatch.Frequency;
        long tGen0 = System.Diagnostics.Stopwatch.GetTimestamp();

        // 1) NV12 -> RGBA 离屏（已上传到 GPU，后面等的期间占位像素被新帧覆盖也不影响）
        RenderToSrcRgba(w, h, fsr ? 0f : Sharpen);

        // 解绑 RTV 与 PS 输入：接下来 LSFG 要把输出纹理绑成 CS UAV，上一帧残留的 PS SRV 不能和它撞车
        _context.OMSetRenderTargets((ID3D11RenderTargetView?)null, null);
        _context.PSSetShaderResources(0, new ID3D11ShaderResourceView[] { null!, null! });

        // 2) 补帧（上一帧与当前帧之间的中间帧）
        var gen = _lsfg!;
        gen.Run(_srcRgba!);

        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        _lsfgGenEwma = _lsfgGenEwma == 0
            ? (now - tGen0) * 1000.0 / freq
            : _lsfgGenEwma * 0.85 + (now - tGen0) * 1000.0 / freq * 0.15;
        double gapMs = _lastLsfgFrameTs != 0
            ? (now - _lastLsfgFrameTs) * 1000.0 / freq
            : 0;
        _lastLsfgFrameTs = now;

        // 源帧间隔过大（低于约 12fps，如安卓桌面常见 0~10 帧）时，两张真帧在时间上跨了 100~1000ms，
        // 块匹配光流会算出错误位移 → 中间帧鬼影/花屏。此时不插帧，只上真帧（观感就是一顿一顿的正常画面）。
        // 仍照常 gen.Run() 让历史保持最新，等帧率回到正常区间再无缝接上补帧。
        bool tooSlow = gapMs > LsfgMaxGapMs;
        if (tooSlow) _lsfgDebt = 0;   // 丢弃积压的补帧债务，帧率回升时不会突然多补几张

        // 3) 呈现：历史没攒够时只上真帧；攒够后「中间帧 × n → 真帧」，按 源帧间隔/(n+1) 均匀铺开
        double refreshMs = ProbeRefreshMs();
        long hold0 = now;
        if (gen.HistoryReady && !tooSlow)
        {
            int n = gen.GeneratedFrames;
            int target = _lsfgTargetFps;
            if (target > 0)
            {
                // 目标帧率：按源帧间隔算该补几张中间帧（含真帧总共 target*gap/1000 帧），
                // 不足一张的余数累计到下一帧，长期平均对准目标；源帧率已超过目标时就不插。
                n = 0;
                if (gapMs > 0.5)
                {
                    _lsfgDebt += target * gapMs / 1000.0 - 1.0;
                    n = (int)Math.Floor(_lsfgDebt);
                    if (n < 0) n = 0;
                    if (n > gen.GeneratedFrames) n = gen.GeneratedFrames;
                    _lsfgDebt -= n;
                    if (_lsfgDebt < -1.0) _lsfgDebt = -1.0;
                }
            }
            else
            {
                _lsfgDebt = 0;
            }

            // vblank 容量封顶：一个源周期里塞不下 n+1 张输出帧，多出的要么被合成器合并，
            // 要么把 Present 阻塞住（60Hz 出 3 张能卡 50ms）反而把真帧压得更晚。
            // 参考实现同样规则：刷新率 ≥100Hz 才允许 4x，60Hz 只允许 2x。
            if (refreshMs > 0.5)
            {
                int fit = (int)Math.Floor(gapMs / refreshMs) - 1;
                if (n > fit) n = fit;
                if (refreshMs > 10.0 && n > 1) n = 1;
                if (n < 0) n = 0;
            }
            _lsfgLastN = n;

            if (n > 0)
            {
                // 均匀铺开，但相邻间隔至少一个刷新周期，否则两次 Present 落在同一个 vblank 里等于白花
                double stepMs = gapMs / (n + 1);
                if (refreshMs > 0.5 && stepMs < refreshMs) stepMs = refreshMs;
                if (stepMs > 25) stepMs = 25;
                for (int i = 0; i < n; i++)
                {
                    PresentTexture(_lsfgDests![i], w, h, fsr, false);
                    // 开垂直同步时 Present 自己会阻塞等 vblank，再睡就是双倍等待
                    if (i < n - 1 && !VSync) PreciseSleepMs(stepMs);
                }
                if (!VSync) PreciseSleepMs(stepMs);
            }
        }
        long hold1 = System.Diagnostics.Stopwatch.GetTimestamp();
        double holdMs = gen.HistoryReady && !tooSlow ? (hold1 - hold0) * 1000.0 / freq : 0;
        _lsfgHoldEwma = _lsfgHoldEwma == 0
            ? holdMs
            : _lsfgHoldEwma * 0.85 + holdMs * 0.15;
        PresentTexture(_srcRgbaSrv!, w, h, fsr);
    }

    /// <summary>
    /// 探测窗口所在显示器的刷新周期（毫秒）。每秒最多探一次，跨屏拖动后自动跟上；
    /// 探测失败返回 0，调用方保持原有行为（不封顶）。
    /// </summary>
    private double ProbeRefreshMs()
    {
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_refreshMs > 0.5 && now - _refreshProbeTs < System.Diagnostics.Stopwatch.Frequency) return _refreshMs;
        _refreshProbeTs = now;

        double ms = 0;
        try
        {
            const int MonitorDefaultToNearest = 2;
            string? device = null;
            IntPtr mon = Win32Native.MonitorFromWindow(_hwnd, MonitorDefaultToNearest);
            if (mon != IntPtr.Zero)
            {
                var info = new Win32Native.NativeMonitorInfo
                {
                    Size = Marshal.SizeOf<Win32Native.NativeMonitorInfo>()
                };
                if (Win32Native.GetMonitorInfoW(mon, ref info)) device = info.DeviceName;
            }
            var dm = new Win32Native.NativeDevMode();
            // 两个字段都要合理：DmSize 证明头部偏移读对了（驱动实际报 188，不是文档的 220），
            // 频率范围防止读到旁边的 dmLogPixels(32) / dmBitsPerPel 之类垃圾值
            if (Win32Native.EnumDisplaySettingsW(device, Win32Native.EnumCurrentSettings, ref dm)
                && dm.DmSize >= 150 && dm.DmSize <= 260
                && dm.DmDisplayFrequency >= 24 && dm.DmDisplayFrequency <= 600)
                ms = 1000.0 / dm.DmDisplayFrequency;
        }
        catch (Exception e)
        {
            Logger.D("刷新率探测失败（补帧倍率不封顶）: " + e.Message);
        }
        if (ms <= 0.5) return _refreshMs;
        if (_refreshMs <= 0.5)
            Logger.I($"屏幕刷新率: {1000.0 / ms:F0}Hz（补帧倍率与节奏按此对齐）");
        _refreshMs = ms;
        return _refreshMs;
    }

    private void PresentTexture(ID3D11ShaderResourceView srv, int srcW, int srcH, bool fsr, bool rcas = true)
    {
        if (fsr)
        {
            var (fx, fy, fw, fh) = ComputeViewport(srcW, srcH);
            int dstW = Math.Max(1, (int)MathF.Round(fw));
            int dstH = Math.Max(1, (int)MathF.Round(fh));
            if (!rcas)
            {
                // 生成帧只跳 RCAS（多出来的一遍全屏锐化 pass），放大质量仍由 EASU 保证；
                // 补帧开启时每张输出帧都跑一遍超分是 GPU 占用与延迟的主要额外来源。
                DrawEasuToBackbuffer(srv, srcW, srcH, (int)MathF.Round(fx), (int)MathF.Round(fy), dstW, dstH, RcasSharpness);
                PresentSwapChain();
                return;
            }
            EnsureUpscaled(dstW, dstH);
            DrawEasu(srv, srcW, srcH, dstW, dstH, RcasSharpness);
            DrawRcas((int)MathF.Round(fx), (int)MathF.Round(fy), dstW, dstH, RcasSharpness);
            return;
        }

        var (vx, vy, vw, vh) = ComputeViewport(srcW, srcH);
        _context.OMSetRenderTargets(_rtv, null);
        _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 1f));
        _context.RSSetViewports(new[] { new Viewport(vx, vy, vw, vh, 0f, 1f) });
        _context.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        _context.VSSetShader(_vs);
        _context.PSSetShader(_blitPs);
        _context.PSSetShaderResources(0, new[] { srv });
        _context.PSSetSamplers(0, new[] { _sampler });
        _context.Draw(3, 0);
        PresentSwapChain();
    }

    /// <summary>毫秒级等待（Thread.Sleep 粒度粗，粗睡 + 尾段自旋凑精度）。</summary>
    private static void PreciseSleepMs(double ms)
    {
        if (ms <= 0.3) return;
        long freq = System.Diagnostics.Stopwatch.Frequency;
        long target = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(ms * freq / 1000.0);
        while (true)
        {
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double remain = (target - now) * 1000.0 / freq;
            if (remain <= 0) break;
            if (remain > 2.2) Thread.Sleep(1);
            else Thread.SpinWait(50);
        }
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
        // 先把最后一帧刷成黑再交回窗口：否则交换链释放后 DWM 可能继续显示最后一帧视频，
        // 盖住断开后 GDI 画的初始引导页。
        try
        {
            if (_rtv != null && _swapChain != null && _context != null)
            {
                _context.OMSetRenderTargets(_rtv, null);
                _context.ClearRenderTargetView(_rtv, new Color4(0f, 0f, 0f, 1f));
                _swapChain.Present(0, PresentFlags.None);
                _context.Flush();
            }
        }
        catch { }
        _texY?.Dispose();
        _texUV?.Dispose();
        _srvY?.Dispose();
        _srvUV?.Dispose();
        _rtv?.Dispose();
        _cb?.Dispose();
        _sampler?.Dispose();
        _vs?.Dispose();
        _ps?.Dispose();
        _blitPs?.Dispose();
        _easuPs?.Dispose();
        _rcasPs?.Dispose();
        _fsrCb?.Dispose();
        _upRtv?.Dispose();
        _upSrv?.Dispose();
        _upTex?.Dispose();
        _srcRgbaRtv?.Dispose();
        _srcRgbaSrv?.Dispose();
        _srcRgba?.Dispose();
        ReleaseLsfg();
        _swapChain?.Dispose();
        _context?.Dispose();
        _device?.Dispose();
    }
}
