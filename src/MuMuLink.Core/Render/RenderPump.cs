using System.Runtime.InteropServices;
using System.Diagnostics;
using MuMuLink.Core.Media;
using MuMuLink.Core.Utils;

namespace MuMuLink.Core.Render;

/// <summary>
/// 把"解码线程"和"上屏线程"分开。
/// 之前两者是同一条线程：一旦 Present 因为窗口不可见/被遮挡而回压，整条解码链就跟着冻住，
/// 表现就是"只出一帧然后画面卡死"。现在解码线程只负责交帧，上屏线程按自己的节奏取。
/// </summary>
public sealed class RenderPump : IDisposable
{
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hWnd);

    /// <summary>预分配到 4K NV12 大小，之后指针恒定不变，避免复制与呈现并发时数组被换掉。</summary>
    private const int MaxPixels = 3840 * 2160 * 3 / 2;

    private readonly D3D11Renderer _renderer;
    private readonly IntPtr _hwnd;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _wake = new(false);
    private readonly Thread _thread;
    private readonly byte[] _pixels = new byte[MaxPixels];
    private readonly GCHandle _pin;

    private int _w, _h;
    private long _ptsUs, _recvTs, _decodeDoneTs;
    private bool _fresh;
    private volatile bool _stopping;
    private long _submits, _presents, _skippedInvisible, _slowPresent;

    /// <summary>上屏完成后回调（用于统计），在渲染线程上触发。</summary>
    public Action<RawFrame, long>? OnPresented;

    public RenderPump(D3D11Renderer renderer, IntPtr hwnd)
    {
        _renderer = renderer;
        _hwnd = hwnd;
        _pin = GCHandle.Alloc(_pixels, GCHandleType.Pinned);
        _thread = new Thread(Loop) { IsBackground = true, Name = "render-pump", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    public long Submits => Interlocked.Read(ref _submits);
    public long Presents => Interlocked.Read(ref _presents);
    /// <summary>真正 Present 到窗口的输出帧数（开启补帧时是真帧的 2~4 倍）。</summary>
    public long OutputPresents => _renderer.OutputPresents;
    public long SkippedInvisible => Interlocked.Read(ref _skippedInvisible);
    public long SlowPresents => Interlocked.Read(ref _slowPresent);

    /// <summary>解码线程调用：只复制像素，不呈现。永远只保留最新一帧，不排队，所以不会越积越延迟。</summary>
    public void Submit(in RawFrame f)
    {
        if (f.Width <= 0 || f.Height <= 0) return;
        long need = (long)f.Width * f.Height * 3 / 2;
        if (need > MaxPixels) { Logger.W($"帧尺寸过大，跳过: {f.Width}x{f.Height}"); return; }

        lock (_gate)
        {
            unsafe
            {
                fixed (byte* dst = _pixels)
                {
                    byte* s = (byte*)f.Y, d = dst, duv = dst + (long)f.Width * f.Height;
                    int rowBytes = f.Width;
                    for (int y = 0; y < f.Height; y++)
                        Buffer.MemoryCopy(s + (long)y * f.YPitch, d + (long)y * rowBytes, rowBytes, rowBytes);
                    byte* suv = (byte*)f.UV;
                    for (int y = 0; y < f.Height / 2; y++)
                        Buffer.MemoryCopy(suv + (long)y * f.UVPitch, duv + (long)y * rowBytes, rowBytes, rowBytes);
                }
            }
            _w = f.Width;
            _h = f.Height;
            _ptsUs = f.PtsUs;
            _recvTs = f.RecvTimestamp;
            _decodeDoneTs = f.DecodeDoneTimestamp;   // 解码真正完成的时刻，分段计时要用它
            _fresh = true;
        }
        Interlocked.Increment(ref _submits);
        _wake.Set();
    }

    private void Loop()
    {
        while (!_stopping)
        {
            _wake.Wait(1000);
            _wake.Reset();

            bool had;
            int w, h;
            long pts, recv, decDone;
            lock (_gate)
            {
                had = _fresh;
                _fresh = false;
                w = _w; h = _h; pts = _ptsUs; recv = _recvTs; decDone = _decodeDoneTs;
            }
            if (!had || w <= 0 || h <= 0) continue;

            // 窗口最小化/不可见时 Present 会被系统回压，直接丢帧，别把整条链堵住
            if (_hwnd != IntPtr.Zero && (IsIconic(_hwnd) || !IsWindowVisible(_hwnd)))
            {
                Interlocked.Increment(ref _skippedInvisible);
                continue;
            }

            long t0 = Stopwatch.GetTimestamp();
            IntPtr y = _pin.AddrOfPinnedObject();
            var frame = new RawFrame
            {
                Y = y,
                UV = IntPtr.Add(y, w * h),
                YPitch = w,
                UVPitch = w,
                Width = w,
                Height = h,
                PtsUs = pts,
                RecvTimestamp = recv,
                DecodeDoneTimestamp = decDone != 0 ? decDone : t0,
            };

            try
            {
                _renderer.Render(frame);
            }
            catch (Exception e) { Logger.E("渲染异常", e); continue; }
            long t1 = Stopwatch.GetTimestamp();

            if ((t1 - t0) * 1000.0 / Stopwatch.Frequency > 40) Interlocked.Increment(ref _slowPresent);
            Interlocked.Increment(ref _presents);
            OnPresented?.Invoke(frame, t1);
        }
    }

    public void Resize(int w, int h) => _renderer.Resize(w, h);

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        try { _thread.Join(400); } catch { }
        try { _pin.Free(); } catch { }
        _wake.Dispose();
    }
}
