using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Hides a "ghost" button that a faulty controller reports together with another one (factory defect seen on a
/// G7 Pro: D-pad down also reports RB, often a few ms BEFORE the D-pad itself). A ghost press starts within
/// <c>windowMs</c> of the source press, before or after it. An RB press that arrives while ↓ is not held is held
/// back for up to <c>windowMs</c>: if ↓ follows it was a ghost and stays hidden until it is released; if not it
/// is passed on (a real RB, late by at most <c>windowMs</c>). While something is held back <see cref="PendingUntil"/>
/// says when to call <see cref="Apply"/> again even if the pad does not change.
/// </summary>
public sealed class GhostFilter(PadButtons source, PadButtons ghost, int windowMs = 40, int graceMs = 40)
{
    enum Mode { Idle, Pending, Hiding, Passing }
    Mode mode;
    bool srcHeld, ghHeld;
    long srcDownAt = long.MinValue / 2, pendingUntil, srcUpAt = long.MinValue / 2;

    public long Suppressed { get; private set; }
    /// <summary>Time (ms) at which a held-back press must be re-evaluated, or null.</summary>
    public long? PendingUntil => mode == Mode.Pending ? pendingUntil : null;

    public PadState Apply(PadState s, long nowMs)
    {
        bool src = (s.Buttons & source) != 0, gh = (s.Buttons & ghost) != 0;
        if (src && !srcHeld) srcDownAt = nowMs;
        if (!src && srcHeld) srcUpAt = nowMs;

        if (!gh) mode = Mode.Idle;
        else if (!ghHeld) // new press
        {
            if (src) mode = nowMs - srcDownAt <= windowMs ? Ghost() : Mode.Passing;
            else { mode = Mode.Pending; pendingUntil = nowMs + windowMs; }
        }
        else if (mode == Mode.Pending)
        {
            if (src) mode = Ghost();
            else if (nowMs >= pendingUntil) mode = Mode.Passing;
        }
        else if (mode == Mode.Hiding && !src && nowMs - srcUpAt > graceMs) mode = Mode.Passing; // ↓ long gone: RB held on purpose

        srcHeld = src; ghHeld = gh;
        return mode is Mode.Pending or Mode.Hiding ? s with { Buttons = s.Buttons & ~ghost } : s;
    }

    Mode Ghost() { Suppressed++; return Mode.Hiding; }
}
