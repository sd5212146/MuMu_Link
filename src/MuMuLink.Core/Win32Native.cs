using System.Runtime.InteropServices;

namespace MuMuLink.Core;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeRect
{
    public int Left, Top, Right, Bottom;
}

internal static class Win32Native
{
    [DllImport("user32.dll")]
    public static extern bool GetClientRect(IntPtr hWnd, out NativeRect lpRect);

    [DllImport("user32.dll")]
    public static extern bool IsWindowVisible(IntPtr hWnd);

    [DllImport("user32.dll")]
    public static extern bool IsIconic(IntPtr hWnd);

    // ---- 屏幕刷新率探测（补帧倍率与 pacing 要对齐 vblank）----

    [DllImport("user32.dll")]
    public static extern IntPtr MonitorFromWindow(IntPtr hWnd, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool GetMonitorInfoW(IntPtr hMonitor, ref NativeMonitorInfo info);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern bool EnumDisplaySettingsW(string? deviceName, int modeNum, ref NativeDevMode devMode);

    public const int EnumCurrentSettings = -1;

    /// <summary>
    /// DEVMODEW 只取需要的两个字段，用 Explicit 布局钉死偏移（头文件 pack(2)：设备名 WCHAR[32] 后
    /// 四个 WORD 使 dmSize 落在 68；打印/表单字段使 dmDisplayFrequency 落在 184）。
    /// 实测本机（120Hz）：[68]=188、[184]=120；驱动报的 dmSize 并不等于文档上的 220，
    /// 所以只校验它在合理区间，不卡死具体值（校验脚本：DEV/tools/probe_devmode.ps1）。
    /// </summary>
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    public struct NativeDevMode
    {
        [FieldOffset(68)] public short DmSize;
        [FieldOffset(184)] public int DmDisplayFrequency;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct NativeMonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string DeviceName;
    }
}
