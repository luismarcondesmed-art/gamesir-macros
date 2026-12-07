using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

/// <summary>"Manter" (hold) and "Remapear" (remap) modes.</summary>
public class MacroModesTests
{
    static (MacroEngine Engine, RecordingOutput Out) Create(Macro m, BackButton b = BackButton.L4)
    {
        var o = new RecordingOutput();
        var e = new MacroEngine(o, new FastDelay());
        var p = Profile.CreateDefault("t");
        p[b].Enabled = true;
        p[b].Macro = m;
        e.Load(p);
        return (e, o);
    }

    [Fact]
    public void Hold_keeps_tapped_buttons_pressed_until_release()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Hold, Steps = { MacroStep.Tap(PadButtons.A, 20), MacroStep.Tap(PadButtons.B, 20) } });
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => o.Snapshot.Length == 2);
        Thread.Sleep(60);
        Assert.Equal(new[] { "+A", "+B" }, o.Snapshot);
        Assert.True(e.IsRunning(BackButton.L4));
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => o.Snapshot.Length == 4);
        Assert.Equal(new[] { "+A", "+B" }, o.Snapshot[..2]);
        Assert.Equal(new[] { "-A", "-B" }, o.Snapshot[2..].Order().ToArray());
    }

    [Fact]
    public void Hold_keeps_timed_axis_until_release()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Hold, Steps = { MacroStep.Move(PadAxis.RightTrigger, 255, 20) } });
        e.OnTrigger(BackButton.L4, true);
        Thread.Sleep(80);
        Assert.Equal(new[] { "RightTrigger=255" }, o.Snapshot);
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => o.Snapshot.Length == 2);
        Assert.Equal("RightTrigger=0", o.Snapshot[1]);
    }

    [Fact]
    public void Hold_test_run_from_editor_plays_normally()
    {
        var (e, o) = Create(new Macro());
        e.Test(new Macro { Mode = MacroMode.Hold, Steps = { MacroStep.Tap(PadButtons.Y, 10) } });
        Wait.Until(() => o.Snapshot.Length == 2);
        Assert.Equal(new[] { "+Y", "-Y" }, o.Snapshot);
    }

    [Theory]
    [InlineData(RemapTarget.A, "+A", "-A")]
    [InlineData(RemapTarget.View, "+Back", "-Back")]
    [InlineData(RemapTarget.RT, "RightTrigger=255", "RightTrigger=0")]
    [InlineData(RemapTarget.LeftStickUp, "LeftY=32767", "LeftY=0")]
    [InlineData(RemapTarget.RightStickLeft, "RightX=-32768", "RightX=0")]
    public void Remap_mirrors_press_and_release(RemapTarget target, string down, string up)
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Remap, RemapTo = new() { target } });
        e.OnTrigger(BackButton.L4, true);
        Assert.Equal(new[] { down }, o.Snapshot); // synchronous, no thread
        e.OnTrigger(BackButton.L4, true);         // auto-repeat ignored
        e.OnTrigger(BackButton.L4, false);
        Assert.Equal(new[] { down, up }, o.Snapshot);
    }

    [Fact]
    public void Remap_combo_presses_together_and_releases_in_reverse()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Remap, RemapTo = new() { RemapTarget.RT, RemapTarget.DPadLeft, RemapTarget.B } });
        e.OnTrigger(BackButton.L4, true);
        Assert.Equal(new[] { "RightTrigger=255", "+DPadLeft", "+B" }, o.Snapshot);
        e.OnTrigger(BackButton.L4, false);
        Assert.Equal(new[] { "RightTrigger=255", "+DPadLeft", "+B", "-B", "-DPadLeft", "RightTrigger=0" }, o.Snapshot);
    }

    [Fact]
    public void Hold_sequence_with_partial_release_keeps_the_rest_until_release()
    {
        // RT + left, let go of left, then B; RT and B stay down until the back button is released.
        var (e, o) = Create(new Macro { Mode = MacroMode.Hold, Steps =
        {
            MacroStep.Move(PadAxis.RightTrigger, 255, 0), MacroStep.Press(PadButtons.DPadLeft), MacroStep.Wait(20),
            MacroStep.Release(PadButtons.DPadLeft), MacroStep.Press(PadButtons.B),
        } });
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => o.Snapshot.Length == 4);
        Thread.Sleep(50);
        Assert.Equal(new[] { "RightTrigger=255", "+DPadLeft", "-DPadLeft", "+B" }, o.Snapshot);
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => o.Snapshot.Length == 6);
        Assert.Equal(new[] { "-B", "RightTrigger=0" }, o.Snapshot[4..].OrderBy(x => x).ToArray());
    }

    [Fact]
    public void Settings_fix_an_empty_or_invalid_combo()
    {
        var s = Infrastructure.Persistence.JsonSettingsStore.Deserialize("""{"Profiles":[{"Name":"P","Bindings":[{"Button":"L4","Macro":{"Mode":"Remap","RemapTo":[]}}]}]}""");
        Assert.Equal(new[] { RemapTarget.A }, s.Profiles[0][BackButton.L4].Macro.RemapTo);
    }

    [Fact]
    public void Remap_is_released_when_macros_are_paused_while_held()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Remap, RemapTo = new() { RemapTarget.B } });
        e.OnTrigger(BackButton.L4, true);
        e.Enabled = false;
        Assert.Equal(new[] { "+B", "-B" }, o.Snapshot);
        e.OnTrigger(BackButton.L4, false);
        Assert.Equal(2, o.Snapshot.Length);
    }

    [Fact]
    public void Older_settings_without_new_fields_load_unchanged()
    {
        var s = Infrastructure.Persistence.JsonSettingsStore.Deserialize("""{"Profiles":[{"Name":"P","Bindings":[{"Button":"L4","Enabled":true,"Macro":{"Name":"m","Mode":"WhileHeld","Steps":[{"Kind":"Tap","Button":"A","DurationMs":50}]}}]}]}""");
        var m = s.Profiles[0][BackButton.L4].Macro;
        Assert.Equal(MacroMode.WhileHeld, m.Mode);
        Assert.Single(m.Steps);
        Assert.Equal(new[] { RemapTarget.A }, m.RemapTo);
    }
}
