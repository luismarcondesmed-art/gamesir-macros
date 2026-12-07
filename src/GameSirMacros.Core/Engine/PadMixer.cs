using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Engine;

/// <summary>
/// Combines the physical controller with the macro overlay and forwards the result to the virtual pad.
/// Buttons are OR-ed (reference counted so overlapping macros never release each other's buttons);
/// axes driven by a macro override the physical axis until reset.
/// </summary>
public sealed class PadMixer : IMacroOutput
{
    readonly object gate = new();
    readonly int[] buttonRefs = new int[16];
    readonly int?[] axisOverride = new int?[6];
    PadState physical;
    PadState lastSent;
    bool hasSent;
    Action<PadState>? sink;

    public PadState Output { get { lock (gate) return Compose(); } }
    public PadButtons OverlayButtons { get { lock (gate) return OverlayMask(); } }
    /// <summary>Axes currently driven by a macro.</summary>
    public bool IsAxisOverridden(PadAxis axis) { lock (gate) return axisOverride[(int)axis] is not null; }

    /// <summary>Destination of the composed state; called only when it changes.</summary>
    public void SetSink(Action<PadState>? target)
    {
        lock (gate) { sink = target; hasSent = false; }
        Flush();
    }

    public void UpdatePhysical(in PadState state)
    {
        lock (gate) physical = state;
        Flush();
    }

    public void Press(PadButtons buttons) { Change(buttons, +1); }
    public void Release(PadButtons buttons) { Change(buttons, -1); }

    public void SetAxis(PadAxis axis, int value)
    {
        lock (gate) axisOverride[(int)axis] = value;
        Flush();
    }

    public void ResetAxis(PadAxis axis)
    {
        lock (gate) axisOverride[(int)axis] = null;
        Flush();
    }

    public void ClearOverlay()
    {
        lock (gate) { Array.Clear(buttonRefs); Array.Clear(axisOverride); }
        Flush();
    }

    void Change(PadButtons buttons, int delta)
    {
        lock (gate)
        {
            for (int bit = 0; bit < 16; bit++)
                if (((ushort)buttons & (1 << bit)) != 0)
                    buttonRefs[bit] = Math.Max(0, buttonRefs[bit] + delta);
        }
        Flush();
    }

    PadButtons OverlayMask()
    {
        ushort m = 0;
        for (int bit = 0; bit < 16; bit++) if (buttonRefs[bit] > 0) m |= (ushort)(1 << bit);
        return (PadButtons)m;
    }

    PadState Compose()
    {
        var s = physical with { Buttons = physical.Buttons | OverlayMask() };
        for (int i = 0; i < axisOverride.Length; i++)
            if (axisOverride[i] is int v) s = s.With((PadAxis)i, v);
        return s;
    }

    void Flush()
    {
        Action<PadState>? target;
        PadState s;
        lock (gate)
        {
            target = sink;
            if (target is null) return;
            s = Compose();
            if (hasSent && s == lastSent) return;
            lastSent = s; hasSent = true;
            // Invoke under the lock: keeps submissions strictly ordered across threads.
            target(s);
        }
    }
}
