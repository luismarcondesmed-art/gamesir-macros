using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using Xunit;

namespace GameSirMacros.Core.Tests;

public class GhostFilterTests
{
    static PadState P(PadButtons b) => PadState.Neutral with { Buttons = b };
    const PadButtons Down = PadButtons.DPadDown, Rb = PadButtons.RightShoulder;

    [Fact]
    public void GhostRbWithDpadDownIsHidden()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(Down, f.Apply(P(Down), 0).Buttons);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 5).Buttons);
        Assert.Equal(Down, f.Apply(P(Down | Rb), 300).Buttons);
        Assert.Equal(PadButtons.None, f.Apply(P(Rb), 310).Buttons);   // ghost lets go a bit later: still hidden
        Assert.Equal(PadButtons.None, f.Apply(P(PadButtons.None), 320).Buttons);
        Assert.Equal(Rb, f.Apply(P(Rb), 900).Buttons);               // later real RB passes
        Assert.Equal(1, f.Suppressed);
    }

    [Fact]
    public void RealRbBeforeOrAfterDpadDownPasses()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(Rb, f.Apply(P(Rb), 0).Buttons);
        Assert.Equal(Down | Rb, f.Apply(P(Down | Rb), 200).Buttons);
        Assert.Equal(Down, f.Apply(P(Down), 300).Buttons);
        Assert.Equal(Down | Rb, f.Apply(P(Down | Rb), 600).Buttons); // RB pressed long after Down
    }

    [Fact]
    public void OtherButtonsUntouched()
    {
        var f = new GhostFilter(Down, Rb);
        Assert.Equal(PadButtons.A | Down, f.Apply(P(PadButtons.A | Down | Rb), 0).Buttons);
        Assert.Equal(PadButtons.A, f.Apply(P(PadButtons.A), 10).Buttons);
    }
}
