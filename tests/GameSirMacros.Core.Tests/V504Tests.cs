using GameSirMacros.Infrastructure.Platform;
using Xunit;

namespace GameSirMacros.Core.Tests;

/// <summary>5.0.4: an update waits until no game is open, even with the app's own window in front.</summary>
public class OpenGamesTests
{
    static GameStatus Game(string exe, bool testing = false) => new(true, exe, exe.Replace(".exe", ""), null, testing);

    [Fact]
    public void AGameBehindAnotherWindowStillCountsUntilItsProcessEnds()
    {
        var running = new HashSet<string> { "larp.exe" };
        var g = new OpenGames(running.Contains);
        Assert.Null(g.Current(0));
        g.Saw(Game("larp.exe"));
        g.Saw(GameStatus.None);                      // alt-tab to the desktop
        g.Saw(Game("gamesirmacros.exe", true));      // the app's own window ("test mode") is not a game
        Assert.Equal("larp", g.Current(10));
        running.Clear();
        Assert.Equal("larp", g.Current(500));        // cached for a second
        Assert.Null(g.Current(1500));
        running.Add("larp.exe");
        Assert.Null(g.Current(9000));                // forgotten until seen in front again
        g.Saw(Game("larp.exe"));
        Assert.Equal("larp", g.Current(9001));
    }

    [Fact]
    public void WithTwoGamesOpenItWaitsForBoth()
    {
        var running = new HashSet<string> { "a.exe", "b.exe" };
        var g = new OpenGames(running.Contains);
        g.Saw(Game("a.exe")); g.Saw(Game("b.exe"));
        Assert.Equal("a", g.Current(0));
        running.Remove("a.exe");
        Assert.Equal("b", g.Current(2000));
        running.Remove("b.exe");
        Assert.Null(g.Current(4000));
    }

    [Fact]
    public void RealProcessesAreFoundByExeName()
    {
        var g = new OpenGames();
        g.Saw(Game(Path.GetFileName(Environment.ProcessPath!)));
        Assert.NotNull(g.Current(0));
        g = new OpenGames();
        g.Saw(Game("no-such-game-5-0-4.exe"));
        Assert.Null(g.Current(0));
    }
}
