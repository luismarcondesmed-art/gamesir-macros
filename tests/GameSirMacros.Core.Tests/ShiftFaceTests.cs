using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

/// <summary>Face buttons (A/B/X/Y) take macros only in the Shift layer.</summary>
public class ShiftFaceTests
{
    static (MacroEngine Engine, RecordingOutput Out) Create()
    {
        var o = new RecordingOutput();
        var e = new MacroEngine(o, new FastDelay());
        var p = Profile.CreateDefault("t");
        p.ShiftButton = BackButton.L4;
        var a = p.Layer(BackButton.A, true);
        a.Enabled = true;
        a.Macro = new Macro { Mode = MacroMode.Remap, RemapTo = new() { RemapTarget.Y } };
        e.Load(p);
        return (e, o);
    }

    [Fact]
    public void Normal_layer_has_only_back_buttons_and_shift_layer_has_face_buttons()
    {
        var p = Profile.CreateDefault("t");
        Assert.Equal(BackButtons.Paddles, p.Bindings.Select(b => b.Button));
        Assert.Equal(8, p.ShiftBindings.Count);
        Assert.Contains(p.ShiftBindings, b => b.Button == BackButton.X);
    }

    [Fact]
    public void Old_profiles_gain_face_slots_and_lose_stray_ones()
    {
        var p = Profile.CreateDefault("t");
        p.ShiftBindings.RemoveAll(b => b.Button.IsFace());
        p.Bindings.Add(new ButtonBinding { Button = BackButton.B, Macro = new Macro() });
        p.ShiftButton = BackButton.A; // face buttons cannot be the Shift button
        p.Normalize();
        Assert.Equal(4, p.Bindings.Count);
        Assert.Equal(8, p.ShiftBindings.Count);
        Assert.Null(p.ShiftButton);
    }

    [Fact]
    public void Face_macro_is_bound_only_while_shift_is_held()
    {
        var (e, o) = Create();
        Assert.False(e.ShiftBound(BackButton.A));
        e.OnTrigger(BackButton.L4, true);
        Assert.True(e.ShiftBound(BackButton.A));
        Assert.False(e.ShiftBound(BackButton.B)); // no macro on B
        e.OnTrigger(BackButton.A, true);
        e.OnTrigger(BackButton.L4, false);       // Shift let go first
        Assert.False(e.ShiftBound(BackButton.A));
        e.OnTrigger(BackButton.A, false);        // release still reaches the Shift macro
        Assert.Equal(new[] { "+Y", "-Y" }, o.Snapshot);
    }

    [Fact]
    public void Face_button_does_nothing_in_the_normal_layer()
    {
        var (e, o) = Create();
        e.OnTrigger(BackButton.A, true);
        e.OnTrigger(BackButton.A, false);
        Assert.Empty(o.Snapshot);
    }

    [Fact]
    public void Trigger_keys_only_map_back_buttons()
    {
        var t = new TriggerMap();
        Assert.Equal(0, t[BackButton.A]);
        Assert.Equal(BackButton.R5, t.Resolve(TriggerMap.NumAdd));
    }
}
