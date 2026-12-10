using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>Strength of the four motors of an Xbox-style controller, 0–1 each.</summary>
public readonly record struct Rumble(float Low, float High, float LeftTrigger, float RightTrigger)
{
    public static readonly Rumble Off = default;
    public bool IsOff => Low <= 0 && High <= 0 && LeftTrigger <= 0 && RightTrigger <= 0;

    /// <summary>Per-motor maximum (a feedback pulse over the game's vibration).</summary>
    public static Rumble Max(in Rumble a, in Rumble b) => new(
        Math.Max(a.Low, b.Low), Math.Max(a.High, b.High), Math.Max(a.LeftTrigger, b.LeftTrigger), Math.Max(a.RightTrigger, b.RightTrigger));

    /// <summary>Same value at the resolution motors really have (1/255), so noise below that is not resent.</summary>
    public Rumble Quantized() => new(Q(Low), Q(High), Q(LeftTrigger), Q(RightTrigger));
    static float Q(float v) => MathF.Round(Math.Clamp(v, 0f, 1f) * 255f) / 255f;

    public override string ToString() => $"grande {Low:0.00} pequeno {High:0.00} LT {LeftTrigger:0.00} RT {RightTrigger:0.00}";
}

/// <summary>
/// Turns the vibration a game sends to the virtual Xbox 360 (two motors) into what the real controller plays
/// (two grip motors + two trigger motors). The Xbox 360 has no trigger motors, so their strength is derived:
/// "Automática" follows how far each trigger is pulled (impulse-trigger feel), "Sempre" plays them with the grips.
/// </summary>
public static class HapticMixer
{
    /// <summary>Trigger travel ignored as resting noise (0–255).</summary>
    public const int TriggerDeadzone = 12;

    public static Rumble Mix(byte large, byte small, byte leftTrigger, byte rightTrigger, HapticsSettings s, bool triggerMotors = true)
    {
        if (!s.Enabled || (large == 0 && small == 0)) return Rumble.Off;
        float k = s.Intensity / 100f;
        float low = Clamp01(large / 255f * k), high = Clamp01(small / 255f * k);
        float lt = 0, rt = 0;
        if (triggerMotors && s.TriggerMode != TriggerRumbleMode.Off)
        {
            // Big hits come through the large motor; the small one (engine hum, texture) counts a bit less.
            float source = Math.Max(large, small * 0.75f) / 255f * k * (s.TriggerIntensity / 100f);
            if (s.TriggerMode == TriggerRumbleMode.Always) lt = rt = Clamp01(source);
            else { lt = Clamp01(source * Pull(leftTrigger)); rt = Clamp01(source * Pull(rightTrigger)); }
        }
        return new Rumble(low, high, lt, rt).Quantized();
    }

    /// <summary>0 at rest, 1 fully pulled, linear in between (above the dead zone).</summary>
    public static float Pull(byte v) => v <= TriggerDeadzone ? 0f : (v - TriggerDeadzone) / (255f - TriggerDeadzone);

    /// <summary>Test pattern for the settings page: grips or triggers, at the chosen intensities.</summary>
    public static Rumble Test(bool triggers, HapticsSettings s)
    {
        float k = Math.Max(s.Intensity, 40) / 100f; // a test is never silent, even at 0 %
        return triggers
            ? new Rumble(0, 0, Clamp01(0.8f * k * Math.Max(s.TriggerIntensity, 40) / 100f), Clamp01(0.8f * k * Math.Max(s.TriggerIntensity, 40) / 100f)).Quantized()
            : new Rumble(Clamp01(0.7f * k), Clamp01(0.7f * k), 0, 0).Quantized();
    }

    static float Clamp01(float v) => Math.Clamp(v, 0f, 1f);
}
