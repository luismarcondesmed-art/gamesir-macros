using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

/// <summary>
/// The Shift layer end to end, through the same pieces the agent chains for every controller report:
/// Shift face gate → mixer (what the game sees) ← macro engine (back-button edges).
/// The invariant checked everywhere: once everything is let go, nothing stays pressed on the virtual pad.
/// </summary>
public class ShiftMatrixTests
{
    sealed class Pipeline
    {
        public readonly PadMixer Mixer = new();
        public readonly MacroEngine Engine;

        readonly ShiftFaceGate gate = new();
        public PadState Game = PadState.Neutral;
        public PadButtons EverSeen;

        public Pipeline(Profile p)
        {
            Engine = new MacroEngine(Mixer, new FastDelay(0.05));
            Mixer.SetSink(s => { lock (this) { Game = s; EverSeen |= s.Buttons; } });
            Engine.Load(p);
        }

        /// <summary>A controller report, as AgentRuntime.ProcessPad handles it.</summary>
        public void Pad(PadButtons buttons)
        {

            var s = PadState.Neutral with { Buttons = buttons };
            List<(BackButton Button, bool Down)>? edges = null;
            s = gate.Apply(s, Engine.ShiftBound, ref edges);
            Mixer.UpdatePhysical(s);
            if (edges is not null) foreach (var (b, d) in edges) Engine.OnTrigger(b, d);
        }

        public void Back(BackButton b, bool down) => Engine.OnTrigger(b, down);
        public void Tap(BackButton b) { Back(b, true); Back(b, false); }

        public PadState Seen { get { lock (this) return Game; } }

        public void AssertNothingStuck()
        {
            Wait.Until(() => Engine.ActiveRuns().Count == 0 && Seen == PadState.Neutral);
            Assert.Equal(PadButtons.None, Mixer.OverlayButtons);
        }
    }

    static Macro Remap(params RemapTarget[] t) => new() { Name = "remap", Mode = MacroMode.Remap, RemapTo = t.ToList() };
    static Macro Steps(MacroMode mode, PadButtons b, int ms = 200) => new()
    {
        Name = mode.ToString(), Mode = mode, RepeatDelayMs = 20, TurboRate = 20,
        Steps = new() { new MacroStep { Kind = StepKind.Tap, Button = b, DurationMs = ms } },
    };

    static Profile Make(BackButton shift, BackButton target, Macro normal, Macro shifted)
    {
        var p = Profile.CreateDefault("t");
        p.ShiftButton = shift;
        p[target].Enabled = true; p[target].Macro = normal;
        p.Layer(target, true).Enabled = true; p.Layer(target, true).Macro = shifted;
        return p;
    }

    public static IEnumerable<object[]> ShiftButtons() => BackButtons.Normal.Select(b => new object[] { b });

    [Theory, MemberData(nameof(ShiftButtons))]
    public void Every_back_button_and_Share_can_be_the_Shift_button(BackButton shift)
    {
        var target = shift == BackButton.R4 ? BackButton.L4 : BackButton.R4;
        var x = new Pipeline(Make(shift, target, Remap(RemapTarget.A), Remap(RemapTarget.B)));
        x.Back(shift, true);
        x.Back(target, true);
        Assert.Equal(PadButtons.B, x.Seen.Buttons);
        x.Back(shift, false);                      // Shift let go before the target
        Assert.Equal(PadButtons.B, x.Seen.Buttons); // still the Shift macro until the target is released
        x.Back(target, false);
        x.AssertNothingStuck();
        x.Tap(target);
        Assert.True((x.EverSeen & PadButtons.A) != 0);
        x.AssertNothingStuck();
    }

    [Theory]
    [InlineData(MacroMode.Once)]
    [InlineData(MacroMode.Hold)]
    [InlineData(MacroMode.WhileHeld)]
    [InlineData(MacroMode.Turbo)]
    public void Every_macro_mode_in_the_Shift_layer_runs_and_releases(MacroMode mode)
    {
        var x = new Pipeline(Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Steps(mode, PadButtons.Y)));
        x.Back(BackButton.L4, true);
        x.Back(BackButton.R4, true);
        Wait.Until(() => (x.EverSeen & PadButtons.Y) != 0);
        x.Back(BackButton.L4, false);
        Thread.Sleep(15);
        x.Back(BackButton.R4, false);
        x.AssertNothingStuck();
        Assert.True((x.EverSeen & PadButtons.A) == 0, "the normal-layer macro must not run");
    }

    [Fact]
    public void Toggle_in_the_Shift_layer_is_stopped_by_the_next_press_in_either_layer()
    {
        var x = new Pipeline(Make(BackButton.L4, BackButton.R4, Steps(MacroMode.Once, PadButtons.A), Steps(MacroMode.Toggle, PadButtons.Y, 40)));
        x.Back(BackButton.L4, true);
        x.Tap(BackButton.R4);                      // starts the Shift toggle
        x.Back(BackButton.L4, false);
        Wait.Until(() => x.Engine.IsRunning(BackButton.R4));
        x.Tap(BackButton.R4);                      // normal layer now: stops it instead of being ignored
        x.AssertNothingStuck();
        Assert.False(x.Engine.IsRunning(BackButton.R4));
    }

    [Fact]
    public void Shift_remap_combo_presses_in_order_and_releases_in_reverse()
    {
        var x = new Pipeline(Make(BackButton.L5, BackButton.R5, Remap(RemapTarget.A), Remap(RemapTarget.RT, RemapTarget.B)));
        x.Back(BackButton.L5, true);
        x.Back(BackButton.R5, true);
        Assert.Equal(PadButtons.B, x.Seen.Buttons);
        Assert.Equal(255, x.Seen.RightTrigger);
        x.Back(BackButton.R5, false);
        x.Back(BackButton.L5, false);
        x.AssertNothingStuck();
    }

    [Fact]
    public void Shift_face_button_never_reaches_the_game_while_bound()
    {
        var p = Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B));
        p.Layer(BackButton.A, true).Enabled = true; p.Layer(BackButton.A, true).Macro = Remap(RemapTarget.Y);
        var x = new Pipeline(p);
        x.Back(BackButton.L4, true);
        x.Pad(PadButtons.A);
        Assert.Equal(PadButtons.Y, x.Seen.Buttons);
        x.Back(BackButton.L4, false);              // Shift first
        x.Pad(PadButtons.A);                       // A still held: still hidden
        Assert.Equal(PadButtons.Y, x.Seen.Buttons);
        x.Pad(PadButtons.None);
        x.AssertNothingStuck();
        Assert.True((x.EverSeen & PadButtons.A) == 0, "A leaked to the game");
        x.Pad(PadButtons.A);                       // without Shift A is A again
        Assert.Equal(PadButtons.A, x.Seen.Buttons);
        x.Pad(PadButtons.None);
        x.AssertNothingStuck();
    }

    [Fact]
    public void Face_button_already_down_when_Shift_is_pressed_keeps_going_to_the_game()
    {
        var p = Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B));
        p.Layer(BackButton.X, true).Enabled = true; p.Layer(BackButton.X, true).Macro = Remap(RemapTarget.Y);
        var x = new Pipeline(p);
        x.Pad(PadButtons.X);
        x.Back(BackButton.L4, true);
        x.Pad(PadButtons.X);
        Assert.Equal(PadButtons.X, x.Seen.Buttons);
        x.Pad(PadButtons.None);
        x.Back(BackButton.L4, false);
        x.AssertNothingStuck();
        Assert.True((x.EverSeen & PadButtons.Y) == 0);
    }

    [Fact]
    public void Unbound_face_button_passes_through_during_Shift()
    {
        var x = new Pipeline(Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B)));
        x.Back(BackButton.L4, true);
        x.Pad(PadButtons.B);
        Assert.Equal(PadButtons.B, x.Seen.Buttons);
        x.Pad(PadButtons.None);
        x.Back(BackButton.L4, false);
        x.AssertNothingStuck();
    }

    [Fact]
    public void Profile_switch_while_Shift_is_held_keeps_the_Shift_layer()
    {
        var p = Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B));
        var x = new Pipeline(p);
        x.Back(BackButton.L4, true);
        x.Engine.Load(p);                          // automatic per-game switch, Shift still physically held
        Assert.True(x.Engine.ShiftHeld);
        x.Back(BackButton.R4, true);
        Assert.Equal(PadButtons.B, x.Seen.Buttons);
        x.Back(BackButton.R4, false);
        x.Back(BackButton.L4, false);
        Assert.False(x.Engine.ShiftHeld);
        x.AssertNothingStuck();
    }

    [Fact]
    public void Pause_while_a_Shift_macro_is_held_releases_everything()
    {
        var x = new Pipeline(Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Steps(MacroMode.WhileHeld, PadButtons.Y)));
        x.Back(BackButton.L4, true);
        x.Back(BackButton.R4, true);
        Wait.Until(() => (x.EverSeen & PadButtons.Y) != 0);
        x.Engine.Enabled = false;
        x.AssertNothingStuck();
        x.Engine.Enabled = true;
        x.Back(BackButton.R4, false);
        x.Back(BackButton.L4, false);
        x.AssertNothingStuck();
    }

    [Fact]
    public void Quick_tap_on_Shift_runs_its_own_normal_macro_hold_or_combo_does_not()
    {
        var p = Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B));
        p[BackButton.L4].Enabled = true; p[BackButton.L4].Macro = Remap(RemapTarget.X);
        var x = new Pipeline(p);
        x.Tap(BackButton.L4);
        Wait.Until(() => (x.EverSeen & PadButtons.X) != 0);
        x.AssertNothingStuck();

        x.EverSeen = 0;
        x.Back(BackButton.L4, true);
        x.Tap(BackButton.R4);                      // combined: Shift only
        x.Back(BackButton.L4, false);
        x.AssertNothingStuck();
        Assert.True((x.EverSeen & PadButtons.X) == 0);

        x.Back(BackButton.L4, true);
        Thread.Sleep(MacroEngine.ShiftTapMs + 60); // held long: Shift only
        x.Back(BackButton.L4, false);
        x.AssertNothingStuck();
        Assert.True((x.EverSeen & PadButtons.X) == 0);
    }

    [Fact]
    public void Target_pressed_just_before_Shift_stays_in_the_normal_layer()
    {
        var x = new Pipeline(Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B)));
        x.Back(BackButton.R4, true);
        x.Back(BackButton.L4, true);
        Assert.Equal(PadButtons.A, x.Seen.Buttons);
        x.Back(BackButton.R4, false);
        x.Back(BackButton.L4, false);
        x.AssertNothingStuck();
    }

    [Fact]
    public void Random_mashing_never_leaves_a_button_stuck()
    {
        var p = Make(BackButton.L4, BackButton.R4, Remap(RemapTarget.A), Remap(RemapTarget.B, RemapTarget.LT));
        p[BackButton.R5].Enabled = true; p[BackButton.R5].Macro = Steps(MacroMode.Turbo, PadButtons.X, 10);
        p.Layer(BackButton.R5, true).Enabled = true; p.Layer(BackButton.R5, true).Macro = Steps(MacroMode.WhileHeld, PadButtons.Y, 10);
        p.Layer(BackButton.L5, true).Enabled = true; p.Layer(BackButton.L5, true).Macro = Steps(MacroMode.Once, PadButtons.RightShoulder, 10);
        p.Layer(BackButton.A, true).Enabled = true; p.Layer(BackButton.A, true).Macro = Remap(RemapTarget.Y);
        p.Layer(BackButton.B, true).Enabled = true; p.Layer(BackButton.B, true).Macro = Steps(MacroMode.Hold, PadButtons.X, 10);
        var x = new Pipeline(p);
        var rnd = new Random(1234);
        var backs = new[] { BackButton.L4, BackButton.R4, BackButton.R5, BackButton.L5 };
        var down = new HashSet<BackButton>();
        PadButtons face = 0;
        for (int i = 0; i < 600; i++)
        {
            if (rnd.Next(3) == 0)
            {
                face ^= rnd.Next(2) == 0 ? PadButtons.A : PadButtons.B;
                x.Pad(face);
            }
            else
            {
                var b = backs[rnd.Next(backs.Length)];
                bool d = down.Add(b);
                if (!d) down.Remove(b);
                x.Back(b, d);
            }
            if (rnd.Next(10) == 0) Thread.Sleep(1);
            if (i == 300) x.Engine.Load(p); // a profile switch in the middle of it
        }
        foreach (var b in down) x.Back(b, false);
        x.Pad(PadButtons.None);
        x.AssertNothingStuck();
        Assert.False(x.Engine.ShiftHeld);
    }
}
