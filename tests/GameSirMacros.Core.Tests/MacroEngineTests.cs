using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

public class MacroEngineTests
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
    public void Once_runs_all_steps_in_order()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Once, Steps = { MacroStep.Tap(PadButtons.A, 20), MacroStep.Wait(10), MacroStep.Tap(PadButtons.B, 20) } });
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, false); // release must NOT stop a one-shot macro
        Wait.Until(() => o.Snapshot.Length == 4);
        Assert.Equal(new[] { "+A", "-A", "+B", "-B" }, o.Snapshot);
    }

    [Fact]
    public void Disabled_binding_does_nothing()
    {
        var (e, o) = Create(new Macro { Steps = { MacroStep.Tap(PadButtons.A) } });
        e.OnTrigger(BackButton.L5, true);
        Thread.Sleep(50);
        Assert.Empty(o.Snapshot);
    }

    [Fact]
    public void Engine_disabled_does_nothing()
    {
        var (e, o) = Create(new Macro { Steps = { MacroStep.Tap(PadButtons.A) } });
        e.Enabled = false;
        e.OnTrigger(BackButton.L4, true);
        Thread.Sleep(50);
        Assert.Empty(o.Snapshot);
    }

    [Fact]
    public void WhileHeld_repeats_until_release_and_releases_everything()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.WhileHeld, RepeatDelayMs = 10, Steps = { MacroStep.Press(PadButtons.X), MacroStep.Wait(30) } });
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => o.Snapshot.Count(x => x == "+X") >= 3);
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => !e.IsRunning(BackButton.L4));
        var log = o.Snapshot;
        Assert.Equal(log.Count(x => x == "+X"), log.Count(x => x == "-X"));
        Assert.Equal("-X", log[^1]);
    }

    [Fact]
    public void Toggle_second_press_stops()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Toggle, RepeatDelayMs = 5, Steps = { MacroStep.Tap(PadButtons.Y, 10) } });
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => o.Snapshot.Count(x => x == "+Y") >= 3);
        Assert.True(e.IsRunning(BackButton.L4)); // release does not stop toggle
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => !e.IsRunning(BackButton.L4));
        Thread.Sleep(50); // the macro's own thread still lets the button go after it counts as stopped
        var n = o.Snapshot.Length;
        Thread.Sleep(50);
        Assert.Equal(n, o.Snapshot.Length);
    }

    [Fact]
    public void Turbo_rate_controls_repetition()
    {
        var m = new Macro { Mode = MacroMode.Turbo, TurboRate = 20, Steps = { MacroStep.Tap(PadButtons.RightShoulder, 20) } };
        Assert.Equal(30, m.LoopGapMs); // 50 ms period − 20 ms tap
        var (e, o) = Create(m);
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => o.Snapshot.Count(x => x == "+RightShoulder") >= 5);
        e.OnTrigger(BackButton.L4, false);
        Wait.Until(() => !e.IsRunning(BackButton.L4));
    }

    [Fact]
    public void Key_autorepeat_does_not_restart_macro()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Once, Steps = { MacroStep.Tap(PadButtons.A, 50) } });
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => !e.IsRunning(BackButton.L4));
        Thread.Sleep(30);
        Assert.Equal(new[] { "+A", "-A" }, o.Snapshot);
    }

    [Fact]
    public void Axis_step_moves_then_recentres()
    {
        var (e, o) = Create(new Macro { Steps = { MacroStep.Move(PadAxis.RightTrigger, 255, 20) } });
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => o.Snapshot.Length == 2);
        Assert.Equal(new[] { "RightTrigger=255", "RightTrigger=0" }, o.Snapshot);
    }

    [Fact]
    public void StopAll_releases_held_buttons()
    {
        var (e, o) = Create(new Macro { Mode = MacroMode.Toggle, Steps = { MacroStep.Press(PadButtons.B), MacroStep.Wait(10_000) } });
        e.OnTrigger(BackButton.L4, true);
        Wait.Until(() => o.Snapshot.Contains("+B"));
        e.StopAll();
        Assert.Equal("-B", o.Snapshot[^1]);
    }

    [Fact]
    public void Test_runs_once_even_for_repeating_macros()
    {
        var o = new RecordingOutput();
        var e = new MacroEngine(o, new FastDelay());
        e.Test(new Macro { Mode = MacroMode.Turbo, Steps = { MacroStep.Tap(PadButtons.A, 10) } });
        Wait.Until(() => o.Snapshot.Length == 2);
        Thread.Sleep(50);
        Assert.Equal(2, o.Snapshot.Length);
    }
}
