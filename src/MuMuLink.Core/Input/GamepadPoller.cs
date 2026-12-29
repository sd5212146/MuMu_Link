using System.Runtime.InteropServices;

namespace MuMuLink.Core.Input;

/// <summary>
/// 用 XInput 读取 PC 上的 Xbox 兼容手柄（含多数第三方手柄的 XInput 模式）。
/// 独立线程高频轮询，状态变化才发报文，兼顾跟手与带宽。
/// </summary>
public sealed class GamepadPoller : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")]
    private static extern uint XInputGetState(uint userIndex, out XINPUT_STATE state);

    private const ushort DpadUp = 0x0001, DpadDown = 0x0002, DpadLeft = 0x0004, DpadRight = 0x0008;
    private const ushort Start = 0x0010, Back = 0x0020, LStick = 0x0040, RStick = 0x0080;
    private const ushort LShoulder = 0x0100, RShoulder = 0x0200, Guide = 0x0400;
    private const ushort A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000;

    private const short DeadZoneL = 7849;
    private const short DeadZoneR = 8689;

    private readonly Thread _thread;
    private volatile bool _running;
    private GamepadState _last;

    public int UserIndex { get; set; }
    /// <summary>轮询间隔（毫秒），默认 2ms。</summary>
    public int PollIntervalMs { get; set; } = 2;
    /// <summary>摇杆曲线：0=线性，>0 提高中段灵敏度。</summary>
    public float DeadZoneScale { get; set; } = 1f;

    /// <summary>状态变化时回调（在轮询线程）。</summary>
    public event Action<GamepadState>? StateChanged;
    public bool Connected { get; private set; }

    public GamepadPoller(int userIndex = 0)
    {
        UserIndex = userIndex;
        _thread = new Thread(Loop) { IsBackground = true, Name = "gamepad-poll", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    private void Loop()
    {
        _running = true;
        while (_running)
        {
            try
            {
                if (XInputGetState((uint)UserIndex, out var s) == 0)
                {
                    Connected = true;
                    var st = Translate(s.Gamepad);
                    if (!st.SameAs(_last))
                    {
                        _last = st;
                        StateChanged?.Invoke(st);
                    }
                }
                else
                {
                    Connected = false;
                }
            }
            catch (DllNotFoundException)
            {
                // 没有 XInput（极少见），线程退出即可
                return;
            }
            catch (Exception e) { Utils.Logger.D("手柄轮询异常: " + e.Message); }

            Thread.Sleep(PollIntervalMs);
        }
    }

    private GamepadState Translate(in XINPUT_GAMEPAD g)
    {
        ushort buttons = 0;
        if ((g.wButtons & A) != 0) buttons |= UhidGamepad.South;
        if ((g.wButtons & B) != 0) buttons |= UhidGamepad.East;
        if ((g.wButtons & X) != 0) buttons |= UhidGamepad.West;
        if ((g.wButtons & Y) != 0) buttons |= UhidGamepad.North;
        if ((g.wButtons & LShoulder) != 0) buttons |= UhidGamepad.LeftShoulder;
        if ((g.wButtons & RShoulder) != 0) buttons |= UhidGamepad.RightShoulder;
        if ((g.wButtons & Back) != 0) buttons |= UhidGamepad.Back;
        if ((g.wButtons & Start) != 0) buttons |= UhidGamepad.Start;
        if ((g.wButtons & LStick) != 0) buttons |= UhidGamepad.LeftStick;
        if ((g.wButtons & RStick) != 0) buttons |= UhidGamepad.RightStick;
        if ((g.wButtons & Guide) != 0) buttons |= UhidGamepad.Guide;

        // hat 取值：1=N 2=NE 3=E 4=SE 5=S 6=SW 7=W 8=NW 0=居中
        int hat = 0;
        bool up = (g.wButtons & DpadUp) != 0;
        bool down = (g.wButtons & DpadDown) != 0;
        bool left = (g.wButtons & DpadLeft) != 0;
        bool right = (g.wButtons & DpadRight) != 0;
        if (up && right) hat = 2;
        else if (up && left) hat = 8;
        else if (down && right) hat = 4;
        else if (down && left) hat = 6;
        else if (up) hat = 1;
        else if (right) hat = 3;
        else if (down) hat = 5;
        else if (left) hat = 7;

        // 十字键优先用 hat；若游戏按按钮读 DPAD，也可额外映射到按键位（可选）
        return new GamepadState
        {
            LeftX = Normalize(g.sThumbLX, DeadZoneL),
            // XInput 的 Y 向上为正，安卓摇杆 Y 向下为正，需要翻转
            LeftY = -Normalize(g.sThumbLY, DeadZoneL),
            RightX = Normalize(g.sThumbRX, DeadZoneR),
            RightY = -Normalize(g.sThumbRY, DeadZoneR),
            LeftTrigger = g.bLeftTrigger / 255f,
            RightTrigger = g.bRightTrigger / 255f,
            Buttons = buttons,
            DpadHat = hat,
        };
    }

    private float Normalize(short v, short dz)
    {
        float scale = DeadZoneScale <= 0 ? 1f : DeadZoneScale;
        float zone = dz * scale;
        if (Math.Abs(v) < zone) return 0f;
        float range = short.MaxValue - zone;
        return Math.Clamp((Math.Abs(v) - zone) / range * Math.Sign(v), -1f, 1f);
    }

    public void Dispose()
    {
        _running = false;
        try { _thread.Join(200); } catch { }
    }
}
