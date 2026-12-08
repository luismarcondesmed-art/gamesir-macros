using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using Xunit;

namespace GameSirMacros.Core.Tests;

public class GhostFilterTests
{
    static PadState P(PadButtons b) => PadState.Neutral with { Buttons = b };
    const PadButtons Down = PadButtons.DPadDown, Rb = PadButtons.RightShoulder, None = PadButtons.None;

    [Fact]
    public void GhostAfterDownIsHidden()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(Down, f.Apply(P(Down), 0).Buttons);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 5).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 300).Buttons);
        Assert.Equal(None, f.Apply(P(None), 320).Buttons);
        Assert.Equal(1, f.Suppressed);
    }

    [Fact]
    public void GhostBeforeDownIsHeldBackThenHidden()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 12).Buttons);
        Assert.Equal(-12, f.LastDeltaMs);
        Assert.Equal(None, f.Apply(P(Rb), 200).Buttons);
        Assert.Equal(None, f.Apply(P(None), 205).Buttons);
    }

    /// <summary>The reported bug: RB stays closed after ↓ is released and a quick second ↓ press made it appear.</summary>
    [Fact]
    public void GhostStaysHiddenAcrossQuickSecondPress()
    {
        var f = new GhostFilter(Down, Rb);
        f.Apply(P(Down), 0);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 8).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 120).Buttons);        // ↓ up, RB contact still closed
        Assert.Equal(None, f.Apply(P(Rb), 260).Buttons);        // long after: still the same ghost press
        Assert.Equal(Down, f.Apply(P(Down | Rb), 300).Buttons); // second ↓
        Assert.Equal(None, f.Apply(P(None), 400).Buttons);
    }

    [Fact]
    public void RealRbAloneIsDelayedThenPasses()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(60, f.PendingUntil);
        Assert.Equal(Rb, f.Apply(P(Rb), 60).Buttons);
        Assert.Equal(Rb | Down, f.Apply(P(Rb | Down), 300).Buttons); // real RB held, then ↓: combo works
        Assert.Equal(0, f.Suppressed);
    }

    [Fact]
    public void StrictHidesRbWhileDownHeldAndShortlyAfter()
    {
        var f = new GhostFilter(Down, Rb) { Strict = true };
        f.Apply(P(Down), 0);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 500).Buttons);  // smart would pass this one
        Assert.Equal(None, f.Apply(P(Rb), 600).Buttons);
        Assert.Equal(None, f.Apply(P(None), 610).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 700).Buttons);         // within cooldown: held back
        Assert.Equal(Rb, f.Apply(P(Rb), 900).Buttons);           // later: real
    }

    [Fact]
    public void StrictCooldownAsksForARecheck()
    {
        var f = new GhostFilter(Down, Rb) { Strict = true };
        f.Apply(P(Down), 0);
        f.Apply(P(None), 100);                                   // ↓ up at 100
        Assert.Equal(None, f.Apply(P(Rb), 120).Buttons);         // pending window
        Assert.Equal(180, f.PendingUntil);
        Assert.Equal(None, f.Apply(P(Rb), 180).Buttons);         // real now, but still in the cooldown
        Assert.Equal(251, f.PendingUntil);
        Assert.Equal(Rb, f.Apply(P(Rb), 251 + 10).Buttons);
        Assert.Null(f.PendingUntil);
    }
}
