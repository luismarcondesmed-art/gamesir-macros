using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// The last moments of play, kept in memory only (5.1): the player does something, and then decides it should be a macro.
/// <see cref="LastPlay"/> cuts out the last play: from the last button or trigger let go, back to the last pause.
/// Sticks do not count as activity for the cut, because in most games they never rest. Not thread-safe.
/// </summary>
public sealed class PlayHistory(int capacity = 20_000)
{
    /// <summary>This long without a button or trigger (and with none held) separates one play from the one before.</summary>
    public int PauseMs { get; init; } = 1000;
    /// <summary>A play never goes further back than this (plus <see cref="LeadMs"/>).</summary>
    public int MaxMs { get; init; } = 15_000;
    /// <summary>Stick movement kept before the first button (a direction is often held before the press).</summary>
    public int LeadMs { get; init; } = 400;
    /// <summary>Older plays are not offered: nobody means something from a minute ago.</summary>
    public int MaxAgeMs { get; init; } = 60_000;
    const int TriggerOn = 30;

    readonly (long T, PadState S)[] ring = new (long, PadState)[capacity];
    long written;

    public void Add(in PadState s, long timestampMs) => ring[written++ % capacity] = (timestampMs, s);
    public void Clear() => written = 0;

    static int Activity(in PadState s) => (ushort)(s.Buttons & ~PadButtons.Back)
        | (s.LeftTrigger >= TriggerOn ? 1 << 16 : 0) | (s.RightTrigger >= TriggerOn ? 1 << 17 : 0);

    /// <summary>The last play as macro steps, without the View press that asks for it; empty when there is none.</summary>
    public List<MacroStep> LastPlay(long now)
    {
        long first = Math.Max(0, written - capacity), end = written - 1;
        ref (long T, PadState S) At(long i) => ref ring[i % capacity];
        while (end >= first && (At(end).S.Buttons & PadButtons.Back) != 0) end--; // View held: the request, not the play
        // back to the last change of a button or trigger: whatever the sticks did after it is not part of the play
        while (end > first && Activity(At(end).S) == Activity(At(end - 1).S)) end--;
        if (end <= first || now - At(end).T > MaxAgeMs) return new();

        long start = end; // index of the earliest change that belongs to the play
        for (long i = end; i > first; i--)
        {
            if (Activity(At(i).S) == Activity(At(i - 1).S)) continue;
            bool held = i != end && Activity(At(i).S) != 0; // a long hold is a play, not a pause
            if (!held && At(start).T - At(i).T > PauseMs || At(end).T - At(i).T > MaxMs) break;
            start = i;
        }
        long lead = start;
        while (lead > first && At(start).T - At(lead - 1).T <= LeadMs && Activity(At(lead - 1).S) == Activity(At(start - 1).S)
               && (At(lead - 1).S.Buttons & PadButtons.Back) == 0) lead--;

        var r = new MacroRecorder();
        r.Begin(PadState.Neutral, At(lead).T);
        for (long i = lead; i <= end; i++) { var s = At(i).S; r.Feed(s with { Buttons = s.Buttons & ~PadButtons.Back }, At(i).T); }
        return r.Finish(At(end).T);
    }
}
