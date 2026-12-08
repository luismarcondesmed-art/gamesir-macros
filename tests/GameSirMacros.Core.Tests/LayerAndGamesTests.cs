using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

/// <summary>Shift layer (one back button held changes the others) and per-game profiles.</summary>
public class LayerAndGamesTests
{
    static Macro Remap(RemapTarget t) => new() { Mode = MacroMode.Remap, RemapTo = new() { t } };

    static (MacroEngine Engine, RecordingOutput Out) Create()
    {
        var o = new RecordingOutput();
        var e = new MacroEngine(o, new FastDelay());
        var p = Profile.CreateDefault("t");
        p.ShiftButton = BackButton.L4;
        p[BackButton.R4].Enabled = true;
        p[BackButton.R4].Macro = Remap(RemapTarget.A);
        p.Layer(BackButton.R4, true).Enabled = true;
        p.Layer(BackButton.R4, true).Macro = Remap(RemapTarget.B);
        e.Load(p);
        return (e, o);
    }

    [Fact]
    public void Without_shift_the_normal_layer_runs()
    {
        var (e, o) = Create();
        e.OnTrigger(BackButton.R4, true);
        e.OnTrigger(BackButton.R4, false);
        Assert.Equal(new[] { "+A", "-A" }, o.Snapshot);
    }

    [Fact]
    public void Holding_shift_switches_to_the_second_layer()
    {
        var (e, o) = Create();
        e.OnTrigger(BackButton.L4, true);
        Assert.True(e.ShiftHeld);
        e.OnTrigger(BackButton.R4, true);
        e.OnTrigger(BackButton.R4, false);
        e.OnTrigger(BackButton.L4, false);
        Assert.False(e.ShiftHeld);
        Assert.Equal(new[] { "+B", "-B" }, o.Snapshot);
    }

    [Fact]
    public void Shift_button_itself_outputs_nothing()
    {
        var (e, o) = Create();
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, false);
        Assert.Empty(o.Snapshot);
    }

    [Fact]
    public void Release_goes_to_the_layer_it_was_pressed_in()
    {
        var (e, o) = Create();
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.R4, true);   // pressed in the shift layer → B
        e.OnTrigger(BackButton.L4, false);  // shift let go first
        e.OnTrigger(BackButton.R4, false);  // must still release B, not A
        Assert.Equal(new[] { "+B", "-B" }, o.Snapshot);
    }

    [Fact]
    public void Profile_without_shift_ignores_the_second_layer()
    {
        var o = new RecordingOutput();
        var e = new MacroEngine(o, new FastDelay());
        var p = Profile.CreateDefault("t");
        p[BackButton.L4].Enabled = true;
        p[BackButton.L4].Macro = Remap(RemapTarget.X);
        e.Load(p);
        e.OnTrigger(BackButton.L4, true);
        e.OnTrigger(BackButton.L4, false);
        Assert.Equal(new[] { "+X", "-X" }, o.Snapshot);
    }

    [Theory]
    [InlineData("C:\\Games\\Elden Ring\\eldenring.EXE", "eldenring.exe")]
    [InlineData("  \"Forza\"  ", "forza.exe")]
    [InlineData("cs2.exe", "cs2.exe")]
    public void Game_names_are_normalized(string input, string expected) => Assert.Equal(expected, Profile.NormalizeGame(input));

    [Fact]
    public void Profile_for_game_finds_the_right_slot()
    {
        var s = AppSettings.CreateDefault();
        s.Profiles[2].Games.Add("eldenring.exe");
        s.Normalize();
        Assert.Equal(2, s.ProfileForGame(@"D:\x\EldenRing.exe"));
        Assert.Null(s.ProfileForGame("notepad.exe"));
        Assert.Null(s.ProfileForGame(null));
    }

    [Fact]
    public void Old_settings_get_an_empty_second_layer()
    {
        var p = new Profile { Name = "velho", Bindings = new() };
        p.ShiftBindings = null!;
        p.Games = null!;
        p.Normalize();
        Assert.Equal(9, p.ShiftBindings.Count); // 4 back buttons + Share + A/B/X/Y
        Assert.Equal(5, p.Bindings.Count);
        Assert.Empty(p.Games);
        Assert.Null(p.ShiftButton);
    }
}
