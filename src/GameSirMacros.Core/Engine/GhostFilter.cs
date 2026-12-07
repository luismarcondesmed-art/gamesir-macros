using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Hides a "ghost" button that a faulty controller reports together with another one (factory defect seen on a
/// G7 Pro: D-pad down also reports RB). A ghost press is one that starts within <c>windowMs</c> of the source
/// button's press while the source is held; it stays hidden until it is released (with a short grace after the
/// source is released, as the faulty contact can let go a few ms later). RB pressed clearly before or after
/// D-pad down is real and passes, so Down + RB still works.
/// </summary>
public sealed class GhostFilter(PadButtons source, PadButtons ghost, int windowMs = 40, int graceMs = 40)
{
    bool srcHeld, ghHeld, hiding;
    long srcDownAt = long.MinValue / 2, ghDownAt = long.MinValue / 2, hideUntil = long.MinValue;
    public long Suppressed { get; private set; }

    public PadState Apply(PadState s, long nowMs)
    {
        bool src = (s.Buttons & source) != 0, gh = (s.Buttons & ghost) != 0;
        if (src && !srcHeld) srcDownAt = nowMs;
        if (gh && !ghHeld) ghDownAt = nowMs;
        if (!src && srcHeld && hiding) hideUntil = nowMs + graceMs;

        if (!gh) hiding = false;
        else if (!hiding && src && Math.Abs(ghDownAt - srcDownAt) <= windowMs) { hiding = true; Suppressed++; }
        else if (hiding && !src && nowMs >= hideUntil) hiding = false; // source gone and grace over: treat as real from now

        srcHeld = src; ghHeld = gh;
        return hiding ? s with { Buttons = s.Buttons & ~ghost } : s;
    }
}
