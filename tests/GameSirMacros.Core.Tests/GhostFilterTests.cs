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
        Assert.Equal(Down, f.Apply(P(Down | Rb), 300).Buttons);
        Assert.Equal(None, f.Apply(P(Rb), 310).Buttons);   // ghost lets go a bit later
        Assert.Equal(None, f.Apply(P(None), 320).Buttons);
        Assert.Equal(1, f.Suppressed);
    }

    [Fact]
    public void GhostBeforeDownIsHeldBackThenHidden()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);      // held back
        Assert.Equal(Down, f.Apply(P(Down | Rb), 12).Buttons);
        Assert.Null(f.PendingUntil);
        Assert.Equal(None, f.Apply(P(Rb), 200).Buttons);   // ↓ released first
        Assert.Equal(None, f.Apply(P(None), 205).Buttons);
        Assert.Equal(1, f.Suppressed);
    }

    [Fact]
    public void RealRbAloneIsDelayedThenPasses()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(None, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(40, f.PendingUntil);
        Assert.Equal(Rb, f.Apply(P(Rb), 40).Buttons);      // re-evaluated by the timer
        Assert.Equal(Rb | Down, f.Apply(P(Rb | Down), 300).Buttons); // real RB + ↓ combo
        Assert.Equal(Rb, f.Apply(P(Rb), 400).Buttons);
        Assert.Equal(0, f.Suppressed);
    }

    [Fact]
    public void RbLongAfterDownPasses()
    {
        var f = new GhostFilter(Down, Rb);
        f.Apply(P(Down), 0);
        Assert.Equal(Down | Rb, f.Apply(P(Down | Rb), 500).Buttons);
    }
}
