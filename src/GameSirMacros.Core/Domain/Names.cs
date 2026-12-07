namespace GameSirMacros.Core.Domain;

/// <summary>Display names (pt-BR) for domain values.</summary>
public static class Names
{
    public static string Of(PadButtons b) => b switch
    {
        PadButtons.A => "A", PadButtons.B => "B", PadButtons.X => "X", PadButtons.Y => "Y",
        PadButtons.LeftShoulder => "LB", PadButtons.RightShoulder => "RB",
        PadButtons.LeftThumb => "LS", PadButtons.RightThumb => "RS",
        PadButtons.DPadUp => "↑", PadButtons.DPadDown => "↓", PadButtons.DPadLeft => "←", PadButtons.DPadRight => "→",
        PadButtons.Start => "Menu", PadButtons.Back => "View", PadButtons.Guide => "Xbox",
        PadButtons.None => "—",
        _ => string.Join("+", Enum.GetValues<PadButtons>().Where(x => x != PadButtons.None && b.HasFlag(x)).Select(Of)),
    };

    public static string Of(PadAxis a) => a switch
    {
        PadAxis.LeftX => "Analógico E ↔", PadAxis.LeftY => "Analógico E ↕",
        PadAxis.RightX => "Analógico D ↔", PadAxis.RightY => "Analógico D ↕",
        PadAxis.LeftTrigger => "LT", PadAxis.RightTrigger => "RT", _ => a.ToString(),
    };

    public static string Of(MacroMode m) => m switch
    {
        MacroMode.Once => "Uma vez", MacroMode.WhileHeld => "Repetir", MacroMode.Hold => "Manter", MacroMode.Remap => "Remapear",
        MacroMode.Toggle => "Liga/desliga", MacroMode.Turbo => "Turbo", _ => m.ToString(),
    };

    public static string Describe(MacroStep s) => s.Kind switch
    {
        StepKind.Tap => $"Toque {Of(s.Button)}",
        StepKind.Press => $"Segura {Of(s.Button)}",
        StepKind.Release => $"Solta {Of(s.Button)}",
        StepKind.Wait => "Espera",
        StepKind.Axis => PadState.IsTrigger(s.Axis) && s.Value >= 255 ? $"{Of(s.Axis)} total" : PadState.IsTrigger(s.Axis) && s.Value > 0 ? $"{Of(s.Axis)} parcial {Percent(s)}" : $"{Of(s.Axis)} {Percent(s)}",
        _ => s.Kind.ToString(),
    };

    public static string Percent(MacroStep s) => $"{(int)Math.Round(100.0 * s.Value / PadState.MaxValue(s.Axis))}%";

    public static string Key(int vk) => vk switch
    {
        0x6F => "Num /", 0x6A => "Num *", 0x6D => "Num -", 0x6B => "Num +", 0x6E => "Num ,",
        >= 0x60 and <= 0x69 => "Num " + (vk - 0x60),
        >= 0x70 and <= 0x87 => "F" + (vk - 0x6F),
        >= 0x30 and <= 0x39 or >= 0x41 and <= 0x5A => ((char)vk).ToString(),
        0x20 => "Espaço", 0x0D => "Enter", 0x09 => "Tab", 0x1B => "Esc",
        0 => "—",
        _ => "Tecla 0x" + vk.ToString("X2"),
    };
}
