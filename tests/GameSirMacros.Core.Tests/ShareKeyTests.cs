using GameSirMacros.Core.Domain;

namespace GameSirMacros.Core.Tests;

/// <summary>Share arrives as the screenshot key (PrintScreen) from the controller's keyboard in PC mode.</summary>
public class ShareKeyTests
{
    [Fact]
    public void PrintScreen_resolves_to_Share_and_paddles_win_a_clash()
    {
        var t = new TriggerMap();
        Assert.Equal(BackButton.Share, t.Resolve(0x2C));
        Assert.Equal(0x2C, t[BackButton.Share]);
        t.Share = t.L4;
        Assert.Equal(BackButton.L4, t.Resolve(t.L4));
        t.Share = 0;
        Assert.Null(t.Resolve(0x2C));
    }

    [Fact]
    public void Share_is_used_only_when_a_layer_enables_it()
    {
        var p = Profile.CreateDefault("t");
        Assert.False(p.Uses(BackButton.Share));
        p.Layer(BackButton.Share, true).Enabled = true;
        Assert.False(p.Uses(BackButton.Share)); // no Shift button: that layer is unreachable
        p.ShiftButton = BackButton.L4;
        Assert.True(p.Uses(BackButton.Share));
        p.ShiftButton = null;
        p[BackButton.Share].Enabled = true;
        Assert.True(p.Uses(BackButton.Share));
    }
}

/// <summary>Settings saved by older versions get the new options at their defaults.</summary>
public class NewOptionsDefaultsTests
{
    [Fact]
    public void Old_settings_file_turns_notifications_on_and_has_no_last_version()
    {
        var s = System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{\"SchemaVersion\":3,\"OverlayEnabled\":false}")!;
        Assert.True(s.Notifications);
        Assert.Null(s.LastRunVersion);
        Assert.False(s.OverlayEnabled);
    }
}
