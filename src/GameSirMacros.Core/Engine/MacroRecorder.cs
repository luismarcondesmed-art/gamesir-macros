using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Turns a stream of controller snapshots into macro steps. Feed it every state change
/// (with a millisecond timestamp); <see cref="Finish"/> produces compact steps:
/// press/release pairs with nothing in between become taps, sticks/triggers are quantised.
/// </summary>
public sealed class MacroRecorder
{
    /// <summary>Axis changes smaller than this fraction of full scale are ignored.</summary>
    public double AxisResolution { get; init; } = 0.10;
    /// <summary>Sticks inside this deadzone are treated as centred.</summary>
    public double StickDeadzone { get; init; } = 0.25;
    public int MinWaitMs { get; init; } = 10;

    readonly List<(long T, MacroStep Step)> events = new();
    readonly int[] lastAxis = new int[6];
    PadButtons lastButtons;
    long start = -1;
    long last;
    bool active;

    public bool IsRecording => active;
    public int EventCount => events.Count;

    public void Begin(in PadState initial, long timestampMs)
    {
        events.Clear();
        start = timestampMs; last = timestampMs;
        lastButtons = initial.Buttons;
        for (int i = 0; i < 6; i++) lastAxis[i] = Quantize((PadAxis)i, initial.Get((PadAxis)i));
        active = true;
    }

    public void Feed(in PadState s, long timestampMs)
    {
        if (!active) return;
        last = timestampMs;
        var b = s.Buttons;
        var changed = (ushort)(b ^ lastButtons);
        for (int bit = 0; bit < 16; bit++)
        {
            var mask = (PadButtons)(1 << bit);
            if ((changed & (ushort)mask) == 0) continue;
            events.Add((timestampMs, (b & mask) != 0 ? MacroStep.Press(mask) : MacroStep.Release(mask)));
        }
        lastButtons = b;
        for (int i = 0; i < 6; i++)
        {
            var a = (PadAxis)i;
            var q = Quantize(a, s.Get(a));
            if (q == lastAxis[i]) continue;
            lastAxis[i] = q;
            events.Add((timestampMs, MacroStep.Move(a, q, 0)));
        }
    }

    public List<MacroStep> Finish(long timestampMs)
    {
        active = false;
        // Close anything still held so the macro is self-contained.
        for (int bit = 0; bit < 16; bit++)
        {
            var mask = (PadButtons)(1 << bit);
            if ((lastButtons & mask) != 0) events.Add((timestampMs, MacroStep.Release(mask)));
        }
        for (int i = 0; i < 6; i++)
            if (lastAxis[i] != 0) events.Add((timestampMs, MacroStep.Move((PadAxis)i, 0, 0)));

        var raw = new List<MacroStep>();
        long t = events.Count > 0 ? events[0].T : timestampMs;
        foreach (var (time, step) in events)
        {
            var gap = (int)(time - t);
            if (gap >= MinWaitMs && raw.Count > 0) raw.Add(MacroStep.Wait(gap));
            raw.Add(step);
            t = time;
        }
        return Compact(raw);
    }

    /// <summary>Press X, Wait n, Release X → Tap X (n ms); axis to 0 followed by nothing → dropped.</summary>
    internal static List<MacroStep> Compact(List<MacroStep> steps)
    {
        var o = new List<MacroStep>();
        for (int i = 0; i < steps.Count; i++)
        {
            var s = steps[i];
            if (s.Kind == StepKind.Press && i + 2 < steps.Count
                && steps[i + 1].Kind == StepKind.Wait
                && steps[i + 2].Kind == StepKind.Release && steps[i + 2].Button == s.Button)
            {
                o.Add(MacroStep.Tap(s.Button, steps[i + 1].DurationMs));
                i += 2;
                continue;
            }
            if (s.Kind == StepKind.Press && i + 1 < steps.Count
                && steps[i + 1].Kind == StepKind.Release && steps[i + 1].Button == s.Button)
            {
                o.Add(MacroStep.Tap(s.Button, 30));
                i += 1;
                continue;
            }
            o.Add(s);
        }
        // Merge consecutive waits.
        var merged = new List<MacroStep>();
        foreach (var s in o)
        {
            if (s.Kind == StepKind.Wait && merged.Count > 0 && merged[^1].Kind == StepKind.Wait) merged[^1].DurationMs += s.DurationMs;
            else merged.Add(s);
        }
        while (merged.Count > 0 && merged[^1].Kind == StepKind.Wait) merged.RemoveAt(merged.Count - 1);
        return merged;
    }

    /// <summary>
    /// Post-processes recorded trigger steps: values at/above <paramref name="thresholdPercent"/> (or any
    /// press when <paramref name="alwaysFull"/>) become a full press (255); others keep their partial value.
    /// </summary>
    public static void ApplyTriggerMode(IList<MacroStep> steps, bool alwaysFull, int thresholdPercent)
    {
        int threshold = (int)Math.Round(Math.Clamp(thresholdPercent, 1, 100) / 100.0 * 255);
        foreach (var s in steps)
        {
            if (s.Kind != StepKind.Axis || !PadState.IsTrigger(s.Axis) || s.Value <= 0) continue;
            if (alwaysFull || s.Value >= threshold) s.Value = 255;
        }
    }

    int Quantize(PadAxis a, int v)
    {
        double max = PadState.MaxValue(a);
        double f = v / max;
        if (!PadState.IsTrigger(a) && Math.Abs(f) < StickDeadzone) return 0;
        if (PadState.IsTrigger(a) && f < AxisResolution) return 0;
        var q = Math.Round(f / AxisResolution) * AxisResolution;
        return (int)Math.Clamp(Math.Round(q * max), PadState.IsTrigger(a) ? 0 : short.MinValue, max);
    }
}
