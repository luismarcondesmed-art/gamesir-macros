using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Hides a "ghost" button that a faulty controller reports together with another one (factory defect seen on a
/// G7 Pro: D-pad down also reports RB, sometimes a few ms BEFORE the D-pad, and the RB contact can stay closed
/// after ↓ is released, across a quick second ↓ press).
/// <para>Smart: an RB press that starts within <c>windowMs</c> of a ↓ press (before or after) is a ghost. An RB press
/// without ↓ held is held back for up to <c>windowMs</c> to see if ↓ follows; otherwise it is real and passes. Once
/// a press is classified it keeps that class until RB is released, so a ghost never "turns real" between quick ↓
/// presses. A real RB held before ↓ (RB + ↓ combo) passes.</para>
/// <para>Strict: additionally, RB is never passed while ↓ is held or within <c>cooldownMs</c> after ↓ is released.</para>
/// While something is held back <see cref="PendingUntil"/> says when to call <see cref="Apply"/> again.
/// </summary>
public sealed class GhostFilter(PadButtons source, PadButtons ghost, int windowMs = 60, int cooldownMs = 150)
{
    enum Mode { Idle, Pending, Ghost, Real }
    Mode mode;
    bool srcHeld, ghHeld;
    long srcDownAt = long.MinValue / 2, srcUpAt = long.MinValue / 2, ghDownAt, pendingUntil;

    public bool Strict { get; set; }
    public long Suppressed { get; private set; }
    /// <summary>RB press time minus ↓ press time of the last ghost (ms; negative = RB first). For the log.</summary>
    public long LastDeltaMs { get; private set; }
    long? recheckAt;
    /// <summary>When something is held back only for a while (pending window or strict cooldown): call Apply again then.</summary>
    public long? PendingUntil => recheckAt;

    public PadState Apply(PadState s, long nowMs)
    {
        bool src = (s.Buttons & source) != 0, gh = (s.Buttons & ghost) != 0;
        if (src && !srcHeld) srcDownAt = nowMs;
        if (!src && srcHeld) srcUpAt = nowMs;

        if (!gh) mode = Mode.Idle;
        else if (!ghHeld) // new RB press
        {
            ghDownAt = nowMs;
            if (src) mode = nowMs - srcDownAt <= windowMs ? MarkGhost() : Mode.Real;
            else { mode = Mode.Pending; pendingUntil = nowMs + windowMs; }
        }
        else if (mode == Mode.Pending)
        {
            if (src) mode = MarkGhost();
            else if (nowMs >= pendingUntil) mode = Mode.Real;
        }

        srcHeld = src; ghHeld = gh;
        bool strictBlock = Strict && gh && (src || nowMs - srcUpAt <= cooldownMs);
        bool hide = mode is Mode.Pending or Mode.Ghost || strictBlock;
        recheckAt = mode == Mode.Pending ? pendingUntil
            : strictBlock && !src && mode == Mode.Real ? srcUpAt + cooldownMs + 1 : null;
        return hide ? s with { Buttons = s.Buttons & ~ghost } : s;
    }

    Mode MarkGhost() { Suppressed++; LastDeltaMs = ghDownAt - srcDownAt; return Mode.Ghost; }
}
