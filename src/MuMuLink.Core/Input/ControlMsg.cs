namespace MuMuLink.Core.Input;

/// <summary>
/// 控制通道报文构造。全部字段大端序，与设备端服务的解析逻辑一一对应。
/// 报文在栈上/复用缓冲里拼好，避免每帧分配（触屏移动事件频率很高）。
/// </summary>
public static class ControlMsg
{
    // 消息类型
    public const byte TypeInjectKeycode = 0;
    public const byte TypeInjectText = 1;
    public const byte TypeInjectTouchEvent = 2;
    public const byte TypeInjectScrollEvent = 3;
    public const byte TypeBackOrScreenOn = 4;
    public const byte TypeExpandNotificationPanel = 5;
    public const byte TypeExpandSettingsPanel = 6;
    public const byte TypeCollapsePanels = 7;
    public const byte TypeGetClipboard = 8;
    public const byte TypeSetClipboard = 9;
    public const byte TypeSetDisplayPower = 10;
    public const byte TypeRotateDevice = 11;
    public const byte TypeUhidCreate = 12;
    public const byte TypeUhidInput = 13;
    public const byte TypeUhidDestroy = 14;
    public const byte TypeOpenHardKeyboardSettings = 15;
    public const byte TypeStartApp = 16;
    public const byte TypeResetVideo = 17;
    public const byte TypeResizeDisplay = 21;

    // MotionEvent 动作
    public const byte ActionDown = 0;
    public const byte ActionUp = 1;
    public const byte ActionMove = 2;
    public const byte ActionPointerDown = 5;
    public const byte ActionPointerUp = 6;
    public const byte ActionCancel = 3;

    // 鼠标按键位
    public const int ButtonNone = 0;
    public const int ButtonLeft = 1;
    public const int ButtonRight = 8;
    public const int ButtonMiddle = 32;

    public static void WriteU16BE(Span<byte> b, int off, ushort v)
    {
        b[off] = (byte)(v >> 8);
        b[off + 1] = (byte)v;
    }

    public static void WriteU32BE(Span<byte> b, int off, uint v)
    {
        b[off] = (byte)(v >> 24);
        b[off + 1] = (byte)(v >> 16);
        b[off + 2] = (byte)(v >> 8);
        b[off + 3] = (byte)v;
    }

    public static void WriteU64BE(Span<byte> b, int off, ulong v)
    {
        WriteU32BE(b, off, (uint)(v >> 32));
        WriteU32BE(b, off + 4, (uint)v);
    }

    /// <summary>触屏事件。x/y 用视频像素坐标，screenW/H 必须等于当前视频尺寸。</summary>
    public static Span<byte> Touch(Span<byte> buf, byte action, ulong pointerId, int x, int y,
                                   int screenW, int screenH, float pressure, int actionButton, int buttons)
    {
        buf.Clear();
        buf[0] = TypeInjectTouchEvent;
        buf[1] = action;
        WriteU64BE(buf, 2, pointerId);
        WriteU32BE(buf, 10, (uint)x);
        WriteU32BE(buf, 14, (uint)y);
        WriteU16BE(buf, 18, (ushort)screenW);
        WriteU16BE(buf, 20, (ushort)screenH);
        WriteU16BE(buf, 22, (ushort)Math.Clamp(pressure * 65535f, 0f, 65535f));
        WriteU32BE(buf, 24, (uint)actionButton);
        WriteU32BE(buf, 28, (uint)buttons);
        return buf[..32];
    }

    public static Span<byte> Scroll(Span<byte> buf, int x, int y, int screenW, int screenH,
                                    float hScroll, float vScroll, int buttons)
    {
        buf.Clear();
        buf[0] = TypeInjectScrollEvent;
        WriteU32BE(buf, 1, (uint)x);
        WriteU32BE(buf, 5, (uint)y);
        WriteU16BE(buf, 9, (ushort)screenW);
        WriteU16BE(buf, 11, (ushort)screenH);
        // 实际范围 [-16,16]，编码时按 i16 定点数
        WriteU16BE(buf, 13, (ushort)(short)Math.Clamp(hScroll / 16f * 32767f, -32767f, 32767f));
        WriteU16BE(buf, 15, (ushort)(short)Math.Clamp(vScroll / 16f * 32767f, -32767f, 32767f));
        WriteU32BE(buf, 17, (uint)buttons);
        return buf[..21];
    }

    public static Span<byte> Key(Span<byte> buf, byte action, int keycode, int repeat, int metaState)
    {
        buf.Clear();
        buf[0] = TypeInjectKeycode;
        buf[1] = action;
        WriteU32BE(buf, 2, (uint)keycode);
        WriteU32BE(buf, 6, (uint)repeat);
        WriteU32BE(buf, 10, (uint)metaState);
        return buf[..14];
    }

    public static void Text(Span<byte> buf, string text)
    {
        buf.Clear();
        buf[0] = TypeInjectText;
        int len = System.Text.Encoding.UTF8.GetBytes(text, buf[5..]);
        WriteU32BE(buf, 1, (uint)len);
        // 数据紧跟在长度字段之后（偏移 5）
    }

    public static Span<byte> SetDisplayPower(Span<byte> buf, bool on)
    {
        buf.Clear();
        buf[0] = TypeSetDisplayPower;
        buf[1] = (byte)(on ? 1 : 0);
        return buf[..2];
    }

    public static Span<byte> Simple(Span<byte> buf, byte type)
    {
        buf.Clear();
        buf[0] = type;
        return buf[..1];
    }

    public static Span<byte> BackOrScreenOn(Span<byte> buf, byte action)
    {
        buf.Clear();
        buf[0] = TypeBackOrScreenOn;
        buf[1] = action;
        return buf[..2];
    }

    public static Span<byte> ResizeDisplay(Span<byte> buf, ushort w, ushort h)
    {
        buf.Clear();
        buf[0] = TypeResizeDisplay;
        WriteU16BE(buf, 1, w);
        WriteU16BE(buf, 3, h);
        return buf[..5];
    }

    public static Span<byte> UhidDestroy(Span<byte> buf, ushort id)
    {
        buf.Clear();
        buf[0] = TypeUhidDestroy;
        WriteU16BE(buf, 1, id);
        return buf[..3];
    }

    public static void UhidCreate(Span<byte> buf, ushort id, ushort vendorId, ushort productId,
                                  string name, ReadOnlySpan<byte> descriptor, out int length)
    {
        buf.Clear();
        int o = 0;
        buf[o++] = TypeUhidCreate;
        WriteU16BE(buf, o, id); o += 2;
        WriteU16BE(buf, o, vendorId); o += 2;
        WriteU16BE(buf, o, productId); o += 2;
        int nameLen = System.Text.Encoding.UTF8.GetBytes(name, buf[(o + 1)..]);
        buf[o++] = (byte)nameLen;
        o += nameLen;
        WriteU16BE(buf, o, (ushort)descriptor.Length); o += 2;
        descriptor.CopyTo(buf[o..]);
        o += descriptor.Length;
        length = o;
    }

    public static void UhidInput(Span<byte> buf, ushort id, ReadOnlySpan<byte> report, out int length)
    {
        buf.Clear();
        int o = 0;
        buf[o++] = TypeUhidInput;
        WriteU16BE(buf, o, id); o += 2;
        WriteU16BE(buf, o, (ushort)report.Length); o += 2;
        report.CopyTo(buf[o..]);
        o += report.Length;
        length = o;
    }
}

/// <summary>Android 键码（与 KeyEvent.KEYCODE_* 一致），供键盘映射使用。</summary>
public static class AndroidKey
{
    public const int A = 29;  public const int B = 30;  public const int C = 31;
    public const int D = 32;  public const int E = 33;  public const int F = 34;
    public const int G = 35;  public const int H = 36;  public const int I = 37;
    public const int J = 38;  public const int K = 39;  public const int L = 40;
    public const int M = 41;  public const int N = 42;  public const int O = 43;
    public const int P = 44;  public const int Q = 45;  public const int R = 46;
    public const int S = 47;  public const int T = 48;  public const int U = 49;
    public const int V = 50;  public const int W = 51;  public const int X = 52;
    public const int Y = 53;  public const int Z = 54;
    public const int Num0 = 7;  public const int Num1 = 8;  public const int Num2 = 9;
    public const int Num3 = 10; public const int Num4 = 11; public const int Num5 = 12;
    public const int Num6 = 13; public const int Num7 = 14; public const int Num8 = 15;
    public const int Num9 = 16;
    public const int Space = 62; public const int Enter = 66; public const int Tab = 61;
    public const int Escape = 111; public const int Del = 67; public const int Backspace = 67;
    public const int Home = 3; public const int Back = 4;
    public const int VolumeUp = 24; public const int VolumeDown = 25; public const int Power = 26;
    public const int DpadUp = 19; public const int DpadDown = 20;
    public const int DpadLeft = 21; public const int DpadRight = 22;
    public const int Menu = 82; public const int AppSwitch = 187;
    public const int Left = 21; public const int Right = 22; public const int Up = 19; public const int Down = 20;
    public const int CtrlLeft = 113; public const int ShiftLeft = 57; public const int AltLeft = 58;
    public const int F1 = 131;
}
