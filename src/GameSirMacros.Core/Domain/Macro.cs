namespace GameSirMacros.Core.Domain;

public enum StepKind
{
    /// <summary>Press a button, hold for <see cref="MacroStep.DurationMs"/>, release.</summary>
    Tap,
    /// <summary>Press and keep pressed until released by a later step or the macro ends.</summary>
    Press,
    Release,
    Wait,
    /// <summary>Move a stick or trigger to <see cref="MacroStep.Value"/> for <see cref="MacroStep.DurationMs"/> (0 = until macro end).</summary>
    Axis,
}

public enum MacroMode
{
    /// <summary>Runs once per press.</summary>
    Once,
    /// <summary>Repeats while the back button is held.</summary>
    WhileHeld,
    /// <summary>First press starts repeating, second press stops.</summary>
    Toggle,
    /// <summary>Rapid-fire: repeats at <see cref="Macro.TurboRate"/> presses per second while held.</summary>
    Turbo,
}

public sealed class MacroStep
{
    public StepKind Kind { get; set; }
    public PadButtons Button { get; set; }
    public PadAxis Axis { get; set; }
    public int Value { get; set; }
    public int DurationMs { get; set; }

    public static MacroStep Tap(PadButtons b, int ms = 60) => new() { Kind = StepKind.Tap, Button = b, DurationMs = ms };
    public static MacroStep Press(PadButtons b) => new() { Kind = StepKind.Press, Button = b };
    public static MacroStep Release(PadButtons b) => new() { Kind = StepKind.Release, Button = b };
    public static MacroStep Wait(int ms) => new() { Kind = StepKind.Wait, DurationMs = ms };
    public static MacroStep Move(PadAxis a, int value, int ms) => new() { Kind = StepKind.Axis, Axis = a, Value = value, DurationMs = ms };

    public MacroStep Clone() => (MacroStep)MemberwiseClone();

    /// <summary>Total time this step takes when executed.</summary>
    public int EffectiveDuration => Kind switch
    {
        StepKind.Tap or StepKind.Wait or StepKind.Axis => Math.Max(0, DurationMs),
        _ => 0,
    };
}

public sealed class Macro
{
    public string Name { get; set; } = "";
    public MacroMode Mode { get; set; } = MacroMode.Once;
    /// <summary>Pause between repetitions (WhileHeld / Toggle).</summary>
    public int RepeatDelayMs { get; set; } = 50;
    /// <summary>Presses per second in Turbo mode.</summary>
    public int TurboRate { get; set; } = 12;
    public List<MacroStep> Steps { get; set; } = new();

    public bool Repeats => Mode != MacroMode.Once;
    public bool StopsOnRelease => Mode is MacroMode.WhileHeld or MacroMode.Turbo;

    public int TotalDurationMs => Steps.Sum(s => s.EffectiveDuration);

    /// <summary>Gap inserted between loop iterations.</summary>
    public int LoopGapMs => Mode switch
    {
        MacroMode.Turbo => Math.Max(0, 1000 / Math.Clamp(TurboRate, 1, 60) - TotalDurationMs),
        MacroMode.Once => 0,
        _ => Math.Max(1, RepeatDelayMs),
    };

    public Macro Clone() => new()
    {
        Name = Name, Mode = Mode, RepeatDelayMs = RepeatDelayMs, TurboRate = TurboRate,
        Steps = Steps.Select(s => s.Clone()).ToList(),
    };
}
