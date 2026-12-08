using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Shift + A/B/X/Y: a face button pressed while it has a Shift-layer macro is taken from the game (its press
/// becomes a macro trigger). It stays hidden until it is released, even if Shift is let go first, and a face
/// button already down when Shift is pressed keeps going to the game. Not thread-safe: call under the pad lock.
/// </summary>
public sealed class ShiftFaceGate
{
    const PadButtons FaceMask = PadButtons.A | PadButtons.B | PadButtons.X | PadButtons.Y;
    PadButtons prev, captured;

    /// <summary>Face buttons currently hidden from the game.</summary>
    public PadButtons Captured => captured;

    /// <summary>Returns the state the game should see; <paramref name="edges"/> gets the macro triggers to fire.</summary>
    public PadState Apply(PadState s, Func<BackButton, bool> shiftBound, ref List<(BackButton Button, bool Down)>? edges)
    {
        foreach (var b in BackButtons.Face)
        {
            var pb = b.Pad();
            bool now = (s.Buttons & pb) != 0, was = (prev & pb) != 0;
            if (now && !was && shiftBound(b)) { captured |= pb; (edges ??= new()).Add((b, true)); }
            else if (!now && was && (captured & pb) != 0) { captured &= ~pb; (edges ??= new()).Add((b, false)); }
        }
        prev = s.Buttons & FaceMask;
        return captured == 0 ? s : s with { Buttons = s.Buttons & ~captured };
    }
}
