using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

public class RecorderTests
{
    [Fact]
    public void Press_release_becomes_tap_with_waits()
    {
        var r = new MacroRecorder();
        r.Begin(PadState.Neutral, 0);
        r.Feed(new PadState { Buttons = PadButtons.A }, 100);
        r.Feed(PadState.Neutral, 180);
        r.Feed(new PadState { Buttons = PadButtons.B }, 300);
        r.Feed(PadState.Neutral, 350);
        var steps = r.Finish(1000);
        Assert.Collection(steps,
            s => { Assert.Equal(StepKind.Tap, s.Kind); Assert.Equal(PadButtons.A, s.Button); Assert.Equal(80, s.DurationMs); },
            s => { Assert.Equal(StepKind.Wait, s.Kind); Assert.Equal(120, s.DurationMs); },
            s => { Assert.Equal(StepKind.Tap, s.Kind); Assert.Equal(PadButtons.B, s.Button); Assert.Equal(50, s.DurationMs); });
    }

    [Fact]
    public void Still_held_buttons_are_released_at_finish()
    {
        var r = new MacroRecorder();
        r.Begin(PadState.Neutral, 0);
        r.Feed(new PadState { Buttons = PadButtons.X }, 10);
        var steps = r.Finish(200);
        Assert.Single(steps);
        Assert.Equal(StepKind.Tap, steps[0].Kind);
        Assert.Equal(190, steps[0].DurationMs);
    }

    [Fact]
    public void Small_stick_noise_is_ignored_and_triggers_are_quantised()
    {
        var r = new MacroRecorder();
        r.Begin(PadState.Neutral, 0);
        r.Feed(new PadState { LeftX = 3000 }, 10); // inside deadzone
        r.Feed(new PadState { RightTrigger = 250 }, 20);
        r.Feed(PadState.Neutral, 120);
        var steps = r.Finish(130);
        Assert.Equal(3, steps.Count);
        Assert.Equal(StepKind.Axis, steps[0].Kind);
        Assert.Equal(PadAxis.RightTrigger, steps[0].Axis);
        Assert.Equal(255, steps[0].Value);
        Assert.Equal(100, steps[1].DurationMs);
        Assert.Equal(0, steps[2].Value);
    }
}

public class TriggerModeTests
{
    static List<MacroStep> Steps() => new()
    {
        MacroStep.Move(PadAxis.RightTrigger, 128, 50),
        MacroStep.Move(PadAxis.LeftTrigger, 250, 50),
        MacroStep.Move(PadAxis.RightTrigger, 0, 0),
        MacroStep.Move(PadAxis.LeftX, 20000, 50),
        MacroStep.Tap(PadButtons.A, 60),
    };

    [Fact]
    public void Real_mode_keeps_partial_and_promotes_near_full()
    {
        var s = Steps();
        MacroRecorder.ApplyTriggerMode(s, alwaysFull: false, thresholdPercent: 95);
        Assert.Equal(128, s[0].Value);   // partial stays partial
        Assert.Equal(255, s[1].Value);   // 98% counts as full
        Assert.Equal(0, s[2].Value);     // release untouched
        Assert.Equal(20000, s[3].Value); // sticks untouched
    }

    [Fact]
    public void Full_mode_makes_every_trigger_press_full()
    {
        var s = Steps();
        MacroRecorder.ApplyTriggerMode(s, alwaysFull: true, thresholdPercent: 95);
        Assert.Equal(255, s[0].Value);
        Assert.Equal(255, s[1].Value);
        Assert.Equal(0, s[2].Value);
        Assert.Equal(20000, s[3].Value);
    }
}

public class SettingsTests
{
    [Fact]
    public void Default_settings_have_four_profiles_with_four_buttons()
    {
        var s = AppSettings.CreateDefault();
        Assert.Equal(4, s.Profiles.Count);
        Assert.All(s.Profiles, p => Assert.Equal(5, p.Bindings.Count));
        Assert.Equal(BackButton.L4, s.Triggers.Resolve(TriggerMap.NumDivide));
        Assert.Null(s.Triggers.Resolve(0x41));
    }

    [Fact]
    public void Normalize_repairs_broken_data()
    {
        var s = new AppSettings { ActiveProfile = 9, Profiles = { new Profile { Name = "", Bindings = { new ButtonBinding { Button = BackButton.R5, Macro = null! } } } } };
        s.Normalize();
        Assert.Equal(3, s.ActiveProfile);
        Assert.Equal("Perfil 1", s.Profiles[0].Name);
        Assert.Equal(new[] { BackButton.L4, BackButton.L5, BackButton.R4, BackButton.R5, BackButton.Share }, s.Profiles[0].Bindings.Select(b => b.Button));
        Assert.NotNull(s.Profiles[0][BackButton.R5].Macro);
    }
}
