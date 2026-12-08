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
/// <summary>Macro slots: the four back buttons, Share (read from the raw HID report), and the face buttons, which only
/// take macros in the Shift layer.</summary>
public enum BackButton { L4, L5, R4, R5, A, B, X, Y, Share }

public static class BackButtons
{
    public static readonly BackButton[] Paddles = { BackButton.L4, BackButton.L5, BackButton.R4, BackButton.R5 };
    public static readonly BackButton[] Face = { BackButton.A, BackButton.B, BackButton.X, BackButton.Y };
    /// <summary>Slots of the normal layer: back buttons and Share.</summary>
    public static readonly BackButton[] Normal = { BackButton.L4, BackButton.L5, BackButton.R4, BackButton.R5, BackButton.Share };
    public static bool IsFace(this BackButton b) => b is BackButton.A or BackButton.B or BackButton.X or BackButton.Y;
    /// <summary>Controller button of a face slot (None for paddles).</summary>
    public static PadButtons Pad(this BackButton b) => b switch
    {
        BackButton.A => PadButtons.A, BackButton.B => PadButtons.B, BackButton.X => PadButtons.X, BackButton.Y => PadButtons.Y, _ => PadButtons.None,
    };
}

/// <summary>What a back button becomes in "Remapear" mode: one control of the virtual pad, held 1:1.</summary>
public enum RemapTarget
{
    A, B, X, Y, LB, RB, LT, RT, View, Menu, LS, RS,
    DPadUp, DPadDown, DPadLeft, DPadRight,
    LeftStickUp, LeftStickDown, LeftStickLeft, LeftStickRight,
    RightStickUp, RightStickDown, RightStickLeft, RightStickRight,
}

public static class Remap
{
    /// <summary>The button bit, or the axis and its full value, that <paramref name="t"/> drives.</summary>
    public static (PadButtons Button, PadAxis Axis, int Value) Resolve(RemapTarget t) => t switch
    {
        RemapTarget.A => (PadButtons.A, default, 0),
        RemapTarget.B => (PadButtons.B, default, 0),
        RemapTarget.X => (PadButtons.X, default, 0),
        RemapTarget.Y => (PadButtons.Y, default, 0),
        RemapTarget.LB => (PadButtons.LeftShoulder, default, 0),
        RemapTarget.RB => (PadButtons.RightShoulder, default, 0),
        RemapTarget.View => (PadButtons.Back, default, 0),
        RemapTarget.Menu => (PadButtons.Start, default, 0),
        RemapTarget.LS => (PadButtons.LeftThumb, default, 0),
        RemapTarget.RS => (PadButtons.RightThumb, default, 0),
        RemapTarget.DPadUp => (PadButtons.DPadUp, default, 0),
        RemapTarget.DPadDown => (PadButtons.DPadDown, default, 0),
        RemapTarget.DPadLeft => (PadButtons.DPadLeft, default, 0),
        RemapTarget.DPadRight => (PadButtons.DPadRight, default, 0),
        RemapTarget.LT => (PadButtons.None, PadAxis.LeftTrigger, 255),
        RemapTarget.RT => (PadButtons.None, PadAxis.RightTrigger, 255),
        RemapTarget.LeftStickUp => (PadButtons.None, PadAxis.LeftY, short.MaxValue),
        RemapTarget.LeftStickDown => (PadButtons.None, PadAxis.LeftY, short.MinValue),
        RemapTarget.LeftStickLeft => (PadButtons.None, PadAxis.LeftX, short.MinValue),
        RemapTarget.LeftStickRight => (PadButtons.None, PadAxis.LeftX, short.MaxValue),
        RemapTarget.RightStickUp => (PadButtons.None, PadAxis.RightY, short.MaxValue),
        RemapTarget.RightStickDown => (PadButtons.None, PadAxis.RightY, short.MinValue),
        RemapTarget.RightStickLeft => (PadButtons.None, PadAxis.RightX, short.MinValue),
        RemapTarget.RightStickRight => (PadButtons.None, PadAxis.RightX, short.MaxValue),
        _ => (PadButtons.None, default, 0),
    };

    public static string Name(RemapTarget t) => t switch
    {
        RemapTarget.View => "View", RemapTarget.Menu => "Menu",
        RemapTarget.DPadUp => "Direcional ↑", RemapTarget.DPadDown => "Direcional ↓",
        RemapTarget.DPadLeft => "Direcional ←", RemapTarget.DPadRight => "Direcional →",
        RemapTarget.LeftStickUp => "Analógico E ↑", RemapTarget.LeftStickDown => "Analógico E ↓",
        RemapTarget.LeftStickLeft => "Analógico E ←", RemapTarget.LeftStickRight => "Analógico E →",
        RemapTarget.RightStickUp => "Analógico D ↑", RemapTarget.RightStickDown => "Analógico D ↓",
        RemapTarget.RightStickLeft => "Analógico D ←", RemapTarget.RightStickRight => "Analógico D →",
        _ => t.ToString(),
    };
}

public static class RemapExtensions
{
    /// <summary>"RT + ← + B"</summary>
    public static string Describe(this IEnumerable<RemapTarget> combo) => string.Join(" + ", combo.Select(Remap.Name));
}
