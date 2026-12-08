using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Persistence;

namespace GameSirMacros.Core.Tests;

/// <summary>Settings written by older versions must open in 4.0 without losing macros.</summary>
public class SettingsMigrationTests
{
    // Shape of a 2.x file: paddles only, no Shift layer, no games, no Share key, unknown old fields.
    const string V2 = """
    {
      "ActiveProfile": 1, "MacrosEnabled": true, "OldField": 42,
      "Triggers": { "L4": 111, "L5": 109, "R4": 106, "R5": 107 },
      "Profiles": [
        { "Name": "Perfil 1", "Bindings": [ { "Button": "L4", "Enabled": true, "Macro": { "Name": "Pulo", "Mode": "Once",
            "Steps": [ { "Kind": "Tap", "Button": "A", "DurationMs": 60 } ] } } ] },
        { "Name": "", "Bindings": null }
      ]
    }
    """;

    [Fact]
    public void A_2x_file_keeps_its_macros_and_gains_the_new_slots()
    {
        var s = JsonSettingsStore.Deserialize(V2);
        Assert.Equal(AppSettings.ProfileCount, s.Profiles.Count);
        Assert.Equal(1, s.ActiveProfile);
        var p = s.Profiles[0];
        Assert.True(p[BackButton.L4].Enabled);
        Assert.Equal("Pulo", p[BackButton.L4].Macro.Name);
        Assert.Single(p[BackButton.L4].Macro.Steps);
        foreach (var b in BackButtons.Normal) Assert.NotNull(p[b]);
        Assert.False(p[BackButton.Share].Enabled);
        Assert.Null(p.ShiftButton);
        Assert.Equal(Enum.GetValues<BackButton>().Length, p.ShiftBindings.Count);
        Assert.Equal("Perfil 2", s.Profiles[1].Name);
        Assert.Equal(0x2C, s.Triggers.Share);
        Assert.Equal(111, s.Triggers.L4);
    }

    [Fact]
    public void A_3x_file_with_Share_as_Shift_round_trips()
    {
        var s = AppSettings.CreateDefault();
        s.Profiles[2].ShiftButton = BackButton.Share;
        s.Profiles[2].Layer(BackButton.A, true).Enabled = true;
        s.Profiles[2].Games.Add("Game.exe");
        var back = JsonSettingsStore.Deserialize(JsonSettingsStore.Serialize(s));
        Assert.Equal(BackButton.Share, back.Profiles[2].ShiftButton);
        Assert.True(back.Profiles[2].Layer(BackButton.A, true).Enabled);
        Assert.Contains("game.exe", back.Profiles[2].Games);
    }

    [Fact]
    public void A_face_button_can_not_be_the_Shift_button()
    {
        var s = AppSettings.CreateDefault();
        s.Profiles[0].ShiftButton = BackButton.A;
        var back = JsonSettingsStore.Deserialize(JsonSettingsStore.Serialize(s));
        Assert.Null(back.Profiles[0].ShiftButton);
    }
}
