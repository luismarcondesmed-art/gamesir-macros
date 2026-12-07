using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

public class PadMixerTests
{
    [Fact]
    public void Overlay_is_ored_with_physical_and_only_changes_are_sent()
    {
        var sent = new List<PadState>();
        var m = new PadMixer();
        m.SetSink(sent.Add);
        m.UpdatePhysical(new PadState { Buttons = PadButtons.A });
        m.Press(PadButtons.B);
        m.UpdatePhysical(new PadState { Buttons = PadButtons.A }); // no change → not sent
        m.Release(PadButtons.B);
        Assert.Equal(new[] { PadButtons.None, PadButtons.A, PadButtons.A | PadButtons.B, PadButtons.A }, sent.Select(s => s.Buttons));
    }

    [Fact]
    public void Overlapping_macros_are_reference_counted()
    {
        var m = new PadMixer();
        m.Press(PadButtons.X);
        m.Press(PadButtons.X);
        m.Release(PadButtons.X);
        Assert.Equal(PadButtons.X, m.Output.Buttons);
        m.Release(PadButtons.X);
        Assert.Equal(PadButtons.None, m.Output.Buttons);
    }

    [Fact]
    public void Axis_override_wins_until_reset()
    {
        var m = new PadMixer();
        m.UpdatePhysical(new PadState { RightTrigger = 10, LeftX = 500 });
        m.SetAxis(PadAxis.RightTrigger, 255);
        m.SetAxis(PadAxis.LeftX, -40000);
        Assert.Equal(255, m.Output.RightTrigger);
        Assert.Equal(short.MinValue, m.Output.LeftX);
        m.ResetAxis(PadAxis.RightTrigger);
        Assert.Equal(10, m.Output.RightTrigger);
    }
}
