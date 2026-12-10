using System.Collections.Concurrent;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using GameSirMacros.Infrastructure.Output;
using GameSirMacros.Infrastructure.Persistence;
using Microsoft.Extensions.Logging.Abstractions;

namespace GameSirMacros.Core.Tests;

public class HapticMixerTests
{
    static HapticsSettings S(int intensity = 100, TriggerRumbleMode mode = TriggerRumbleMode.Auto, int trig = 100, bool on = true) =>
        new() { Enabled = on, Intensity = intensity, TriggerMode = mode, TriggerIntensity = trig };

    [Fact]
    public void Silence_and_disabled_play_nothing()
    {
        Assert.True(HapticMixer.Mix(0, 0, 255, 255, S()).IsOff);
        Assert.True(HapticMixer.Mix(255, 255, 255, 255, S(on: false)).IsOff);
    }

    [Fact]
    public void Grips_follow_the_game_scaled_by_intensity()
    {
        var r = HapticMixer.Mix(255, 128, 0, 0, S(intensity: 50));
        Assert.Equal(0.5f, r.Low, 2);
        Assert.Equal(0.25f, r.High, 2);
        var loud = HapticMixer.Mix(200, 0, 0, 0, S(intensity: 150));
        Assert.Equal(1f, loud.Low); // clamped
    }

    [Fact]
    public void Automatic_trigger_vibration_follows_how_far_each_trigger_is_pulled()
    {
        var resting = HapticMixer.Mix(255, 0, 5, 5, S());
        Assert.Equal(0f, resting.LeftTrigger);
        Assert.Equal(0f, resting.RightTrigger);
        var r = HapticMixer.Mix(255, 0, 0, 255, S());
        Assert.Equal(0f, r.LeftTrigger);
        Assert.Equal(1f, r.RightTrigger, 2);
        var half = HapticMixer.Mix(255, 0, 0, 134, S());
        Assert.InRange(half.RightTrigger, 0.45f, 0.55f);
    }

    [Fact]
    public void Always_mode_plays_both_triggers_and_off_mode_none()
    {
        var a = HapticMixer.Mix(255, 0, 0, 0, S(mode: TriggerRumbleMode.Always, trig: 50));
        Assert.Equal(0.5f, a.LeftTrigger, 2);
        Assert.Equal(a.LeftTrigger, a.RightTrigger);
        var off = HapticMixer.Mix(255, 255, 255, 255, S(mode: TriggerRumbleMode.Off));
        Assert.Equal(0f, off.LeftTrigger);
        Assert.Equal(0f, off.RightTrigger);
    }

    [Fact]
    public void Without_trigger_motors_only_grips_play()
    {
        var r = HapticMixer.Mix(255, 255, 255, 255, S(mode: TriggerRumbleMode.Always), triggerMotors: false);
        Assert.Equal(0f, r.LeftTrigger);
        Assert.True(r.Low > 0);
    }

    [Fact]
    public void A_test_is_never_silent()
    {
        Assert.False(HapticMixer.Test(false, S(intensity: 0)).IsOff);
        var t = HapticMixer.Test(true, S(intensity: 0, trig: 0));
        Assert.True(t.LeftTrigger > 0 && t.RightTrigger > 0);
        Assert.Equal(0f, t.Low);
    }
}

public class GameScoringTests
{
    static GameSignals G(string exe = "game.exe") => new() { Exe = exe };

    [Fact]
    public void Never_list_wins_over_everything()
    {
        var v = GameScoring.Evaluate(G() with { UserRule = false, Library = "Steam", Profile = "P1", FullScreen = true });
        Assert.False(v.IsGame);
        Assert.True(v.Final);
    }

    [Fact]
    public void Always_list_makes_anything_a_game_except_the_app_itself()
    {
        Assert.True(GameScoring.Evaluate(G("notepad.exe") with { UserRule = true }).IsGame);
        Assert.False(GameScoring.Evaluate(G("gamesirmacros.exe") with { IsSelf = true, UserRule = true }).IsGame);
    }

    [Theory]
    [InlineData("chrome.exe")]
    [InlineData("explorer.exe")]
    [InlineData("steam.exe")]
    [InlineData("Discord.exe")]
    [InlineData("devenv.exe")]
    public void Browsers_launchers_shell_and_tools_are_not_games(string exe)
    {
        var v = GameScoring.Evaluate(G(exe) with { GraphicsModules = true, ControllerModules = true, FullScreen = true, KnownByWindows = true });
        Assert.False(v.IsGame);
    }

    [Fact]
    public void Profile_library_and_game_bar_are_enough()
    {
        Assert.True(GameScoring.Evaluate(G() with { Profile = "Elden" }).IsGame);
        Assert.Contains("Steam", GameScoring.Evaluate(G() with { Library = "Steam" }).Reason);
        Assert.True(GameScoring.Evaluate(G() with { KnownByWindows = true }).IsGame);
    }

    [Fact]
    public void Heuristics_need_all_three_signals()
    {
        Assert.False(GameScoring.Evaluate(G() with { GraphicsModules = true, FullScreen = true }).IsGame);
        var v = GameScoring.Evaluate(G() with { GraphicsModules = true, ControllerModules = true, FullScreen = true });
        Assert.True(v.IsGame);
        Assert.False(v.Final); // modules load late: may be re-evaluated
        Assert.False(GameScoring.Evaluate(G()).IsGame);
    }

    [Fact]
    public void Shell_popups_are_neutral()
    {
        Assert.True(GameScoring.IsNeutral("SearchHost.exe"));
        Assert.True(GameScoring.IsNeutral(null));
        Assert.False(GameScoring.IsNeutral("game.exe"));
    }
}

public class GameGateTests
{
    [Fact]
    public void Entering_a_game_waits_for_the_enter_delay()
    {
        var g = new GameGate { EnterDelayMs = 800, LeaveDelayMs = 1500 };
        Assert.False(g.Update(0, true, "a.exe"));
        Assert.Equal(800, g.DueAt);
        Assert.False(g.Update(500, true, "a.exe"));
        Assert.True(g.Update(800, true, "a.exe"));
        Assert.True(g.Active);
        Assert.Equal("a.exe", g.Game);
    }

    [Fact]
    public void A_quick_alt_tab_does_not_close_the_gate()
    {
        var g = new GameGate();
        g.Force(true, "a.exe", "teste");
        Assert.False(g.Update(0, false, "explorer.exe"));
        Assert.False(g.Update(700, true, "a.exe")); // back before LeaveDelay
        Assert.False(g.Update(5000, false, "explorer.exe"));
        Assert.False(g.Update(6000, false, "explorer.exe"));
        Assert.True(g.Active);
        Assert.True(g.Update(6500, false, "explorer.exe"));
        Assert.False(g.Active);
        Assert.Null(g.Game);
    }

    [Fact]
    public void Game_to_game_switches_immediately()
    {
        var g = new GameGate();
        g.Force(true, "a.exe", null);
        Assert.True(g.Update(10, true, "b.exe", "Steam"));
        Assert.Equal("b.exe", g.Game);
        Assert.True(g.Active);
    }

    [Fact]
    public void A_different_candidate_restarts_the_wait()
    {
        var g = new GameGate { EnterDelayMs = 800 };
        g.Update(0, true, "a.exe");
        g.Update(600, true, "b.exe");
        Assert.False(g.Update(1000, true, "b.exe"));
        Assert.True(g.Update(1400, true, "b.exe"));
    }
}

public class V41SettingsTests
{
    const string V403 = """
    { "ActiveProfile": 0, "MacrosEnabled": true, "RumblePassthrough": false, "Controller3D": true,
      "Profiles": [ { "Name": "Perfil 1" } ] }
    """;

    [Fact]
    public void A_403_file_migrates_vibration_off_and_ignores_the_3d_field()
    {
        var s = JsonSettingsStore.Deserialize(V403);
        Assert.False(s.Haptics.Enabled);
        Assert.False(s.RumblePassthrough);
        Assert.Equal(AppSettings.CurrentSchema, s.SchemaVersion);
        Assert.True(s.GameDetection.OnlyInGames);
        Assert.Equal(TriggerRumbleMode.Auto, s.Haptics.TriggerMode);
    }

    [Fact]
    public void Default_403_file_keeps_vibration_on()
    {
        var s = JsonSettingsStore.Deserialize("""{ "RumblePassthrough": true }""");
        Assert.True(s.Haptics.Enabled);
    }

    [Fact]
    public void After_migration_the_new_setting_wins_over_the_old_one()
    {
        var s = JsonSettingsStore.Deserialize(V403);
        s.Haptics.Enabled = true;
        var again = JsonSettingsStore.Deserialize(JsonSettingsStore.Serialize(s));
        Assert.True(again.Haptics.Enabled);
        Assert.True(again.RumblePassthrough);
    }

    [Fact]
    public void Intensities_are_clamped()
    {
        var s = JsonSettingsStore.Deserialize("""{ "SchemaVersion": 4, "Haptics": { "Intensity": 900, "TriggerIntensity": -5 } }""");
        Assert.Equal(HapticsSettings.MaxIntensity, s.Haptics.Intensity);
        Assert.Equal(0, s.Haptics.TriggerIntensity);
    }

    [Fact]
    public void Game_rules_move_between_lists_and_never_wins()
    {
        var g = new GameDetectionSettings();
        g.SetRule("Foo.EXE", true);
        Assert.True(g.RuleFor("foo.exe"));
        g.SetRule("foo.exe", false);
        Assert.False(g.RuleFor("FOO.exe"));
        Assert.Empty(g.Always);
        g.SetRule("foo.exe", null);
        Assert.Null(g.RuleFor("foo.exe"));
        var both = new GameDetectionSettings { Always = { "x.exe" }, Never = { "x.exe" } };
        both.Normalize();
        Assert.False(both.RuleFor("x.exe"));
        Assert.Empty(both.Always);
    }
}

public class HapticsPumpTests
{
    sealed class FakeHaptics : IHaptics
    {
        public readonly ConcurrentQueue<Rumble> Writes = new();
        public string? Backend => "Fake";
        public bool TriggerMotors { get; set; } = true;
        public int? BatteryPercent => null;
        public event Action? BackendChanged { add { } remove { } }
        public bool Set(in Rumble rumble) { Writes.Enqueue(rumble); return true; }
        public Rumble Last => Writes.LastOrDefault();
        public void Dispose() { }
    }

    static (HapticsPump, FakeHaptics, HapticsSettings) Make()
    {
        var f = new FakeHaptics();
        var s = new HapticsSettings();
        return (new HapticsPump(f, () => s, NullLogger.Instance), f, s);
    }

    [Fact]
    public void Game_vibration_reaches_the_controller_and_stop_silences_it()
    {
        var (p, f, _) = Make();
        using (p)
        {
            p.SetGame(255, 0);
            Wait.Until(() => f.Last.Low > 0.9f);
            p.Stop("teste");
            Wait.Until(() => f.Last.IsOff);
        }
    }

    [Fact]
    public void Dispose_leaves_the_motors_off()
    {
        var (p, f, _) = Make();
        p.SetGame(200, 200);
        Wait.Until(() => !f.Last.IsOff);
        p.Dispose();
        Assert.True(f.Last.IsOff);
    }

    [Fact]
    public void Disabled_vibration_ignores_the_game_but_a_test_still_plays()
    {
        var (p, f, s) = Make();
        using (p)
        {
            s.Enabled = false;
            p.SetGame(255, 255);
            Thread.Sleep(60);
            Assert.True(f.Writes.All(w => w.IsOff));
            p.Test(true);
            Wait.Until(() => f.Last.RightTrigger > 0);
            Wait.Until(() => f.Last.IsOff, 2000); // test ends by itself
        }
    }

    [Fact]
    public void Repeated_identical_values_are_written_once()
    {
        var (p, f, _) = Make();
        using (p)
        {
            for (int i = 0; i < 50; i++) p.SetGame(100, 50);
            Wait.Until(() => f.Last.Low > 0);
            Thread.Sleep(50);
            Assert.Equal(1, f.Writes.Count(w => !w.IsOff));
        }
    }
}
