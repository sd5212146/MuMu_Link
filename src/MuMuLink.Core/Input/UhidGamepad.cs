namespace MuMuLink.Core.Input;

/// <summary>
/// 通过 UHID 在安卓上虚拟出一个 Xbox360 兼容手柄。
/// 报文布局（15 字节）：左摇杆 X/Y、右摇杆 Rx/Ry（各 16 位，0-65535，中位 32768）、
/// L2/R2 扳机（16 位，0-32767）、16 个按键位图、十字键（4 位 hat）。
/// </summary>
public sealed class UhidGamepad
{
    public const ushort VendorId = 0x045E;   // Microsoft
    public const ushort ProductId = 0x028E;  // Xbox 360 Wired Controller

    // 按键位（byte12-13 的位序）
    public const ushort South = 1 << 0;   // A
    public const ushort East = 1 << 1;    // B
    public const ushort West = 1 << 2;    // X
    public const ushort North = 1 << 3;   // Y
    public const ushort LeftShoulder = 1 << 4;   // LB
    public const ushort RightShoulder = 1 << 5;  // RB
    public const ushort Back = 1 << 6;
    public const ushort Start = 1 << 7;
    public const ushort LeftStick = 1 << 8;
    public const ushort RightStick = 1 << 9;
    public const ushort Guide = 1 << 10;

    private static readonly byte[] ReportDescriptor =
    {
        0x05, 0x01, 0x09, 0x05, 0xA1, 0x01, 0xA1, 0x00,
        0x05, 0x01, 0x09, 0x30, 0x09, 0x31, 0x09, 0x33, 0x09, 0x34,
        0x15, 0x00, 0x27, 0xFF, 0xFF, 0x00, 0x00,
        0x75, 0x10, 0x95, 0x04, 0x81, 0x02,
        0x05, 0x01, 0x09, 0x32, 0x09, 0x35,
        0x15, 0x00, 0x26, 0xFF, 0x7F,
        0x75, 0x10, 0x95, 0x02, 0x81, 0x02,
        0x05, 0x09, 0x19, 0x01, 0x29, 0x10,
        0x15, 0x00, 0x25, 0x01,
        0x95, 0x10, 0x75, 0x01, 0x81, 0x02,
        0x05, 0x01, 0x09, 0x39,
        0x15, 0x01, 0x25, 0x08,
        0x75, 0x04, 0x95, 0x01, 0x81, 0x42,
        0xC0, 0xC0,
    };

    public ushort UhidId { get; }
    public string DeviceName { get; }

    public UhidGamepad(ushort uhidId, string name = "MuMuLink Controller")
    {
        UhidId = uhidId;
        DeviceName = name;
    }

    public void BuildCreate(Span<byte> buf, out int len)
        => ControlMsg.UhidCreate(buf, UhidId, VendorId, ProductId, DeviceName, ReportDescriptor, out len);

    public void BuildDestroy(Span<byte> buf)
    {
        var s = ControlMsg.UhidDestroy(buf, UhidId);
        _ = s.Length;
    }

    /// <summary>摇杆输入约定：-1..1，0 为中位。</summary>
    public void BuildReport(Span<byte> buf, GamepadState st, out int reportLen)
    {
        Span<byte> r = stackalloc byte[15];
        r.Clear();

        Write16(r, 0, RescaleAxis(st.LeftX));
        Write16(r, 2, RescaleAxis(st.LeftY));
        Write16(r, 4, RescaleAxis(st.RightX));
        Write16(r, 6, RescaleAxis(st.RightY));
        Write16(r, 8, (ushort)(Math.Clamp(st.LeftTrigger, 0f, 1f) * 32767f));
        Write16(r, 10, (ushort)(Math.Clamp(st.RightTrigger, 0f, 1f) * 32767f));

        Write16(r, 12, st.Buttons);
        r[14] = (byte)st.DpadHat;

        buf.Clear();
        ControlMsg.UhidInput(buf, UhidId, r, out reportLen);
    }

    private static ushort RescaleAxis(float v) => (ushort)(uint)(Math.Clamp(v, -1f, 1f) * 32767f + 32768);

    private static void Write16(Span<byte> b, int off, ushort v)
    {
        b[off] = (byte)(v & 0xFF);
        b[off + 1] = (byte)(v >> 8);
    }
}

/// <summary>手柄状态（已归一化：轴 -1..1，扳机 0..1）。</summary>
public struct GamepadState
{
    public float LeftX;
    public float LeftY;
    public float RightX;
    public float RightY;
    public float LeftTrigger;
    public float RightTrigger;
    public ushort Buttons;
    /// <summary>0=居中，1..8 对应 N/NE/E/SE/S/SW/W/NW。</summary>
    public int DpadHat;

    public bool SameAs(in GamepadState o) =>
        LeftX == o.LeftX && LeftY == o.LeftY && RightX == o.RightX && RightY == o.RightY &&
        LeftTrigger == o.LeftTrigger && RightTrigger == o.RightTrigger &&
        Buttons == o.Buttons && DpadHat == o.DpadHat;
}
