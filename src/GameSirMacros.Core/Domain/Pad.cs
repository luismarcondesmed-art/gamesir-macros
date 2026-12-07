namespace GameSirMacros.Core.Domain;

/// <summary>Xbox 360 / XInput button bits.</summary>
[Flags]
public enum PadButtons : ushort
{
    None = 0,
    DPadUp = 0x0001, DPadDown = 0x0002, DPadLeft = 0x0004, DPadRight = 0x0008,
    Start = 0x0010, Back = 0x0020, LeftThumb = 0x0040, RightThumb = 0x0080,
    LeftShoulder = 0x0100, RightShoulder = 0x0200, Guide = 0x0400,
    A = 0x1000, B = 0x2000, X = 0x4000, Y = 0x8000,
}

public enum PadAxis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger }

/// <summary>Immutable snapshot of a gamepad (XInput layout).</summary>
public readonly record struct PadState(
    PadButtons Buttons,
    byte LeftTrigger, byte RightTrigger,
    short LeftX, short LeftY, short RightX, short RightY)
{
    public static readonly PadState Neutral = default;

    public int Get(PadAxis axis) => axis switch
    {
        PadAxis.LeftX => LeftX,
        PadAxis.LeftY => LeftY,
        PadAxis.RightX => RightX,
        PadAxis.RightY => RightY,
        PadAxis.LeftTrigger => LeftTrigger,
        PadAxis.RightTrigger => RightTrigger,
        _ => 0,
    };

    public PadState With(PadAxis axis, int value) => axis switch
    {
        PadAxis.LeftX => this with { LeftX = ClampStick(value) },
        PadAxis.LeftY => this with { LeftY = ClampStick(value) },
        PadAxis.RightX => this with { RightX = ClampStick(value) },
        PadAxis.RightY => this with { RightY = ClampStick(value) },
        PadAxis.LeftTrigger => this with { LeftTrigger = ClampTrigger(value) },
        PadAxis.RightTrigger => this with { RightTrigger = ClampTrigger(value) },
        _ => this,
    };

    public static bool IsTrigger(PadAxis a) => a is PadAxis.LeftTrigger or PadAxis.RightTrigger;
    public static int MaxValue(PadAxis a) => IsTrigger(a) ? 255 : short.MaxValue;
    public static short ClampStick(int v) => (short)Math.Clamp(v, short.MinValue, short.MaxValue);
    public static byte ClampTrigger(int v) => (byte)Math.Clamp(v, 0, 255);
}

/// <summary>The four programmable back buttons of the GameSir G7 Pro.</summary>
public enum BackButton { L4, L5, R4, R5 }
