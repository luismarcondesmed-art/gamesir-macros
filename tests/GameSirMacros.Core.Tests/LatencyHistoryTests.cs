using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

public class LatencyHistoryTests
{
    static readonly DateTime T0 = new(2026, 12, 21, 20, 0, 0);
    static LatencyStats W(double p99, double max = 1, long n = 100) => new("x", n, 0.05, 0.05, p99, max, 0, 0);

    static void Play(LatencyHistory h, string game, DateTime from, params double[] p99)
    {
        for (int i = 0; i < p99.Length; i++) h.Add(game, W(p99[i]), W(2, 4), from.AddSeconds(10 * i));
    }

    [Fact]
    public void SessionKeepsTheMedianAndTheWorstP99()
    {
        var h = new LatencyHistory(null);
        Play(h, "a.exe", T0, 0.1, 0.2, 0.9);
        var s = Assert.Single(h.Recent(T0.AddMinutes(1)));
        Assert.Equal(0.2, s.TypicalP99Ms, 3);
        Assert.Equal(0.9, s.WorstP99Ms, 3);
        Assert.Equal(300, s.Samples);
        Assert.True(s.MeetsTarget);
    }

    [Fact]
    public void AnotherGameOrALongPauseStartsANewSession()
    {
        var h = new LatencyHistory(null);
        Play(h, "a.exe", T0, 0.1, 0.1, 0.1);
        Play(h, "b.exe", T0.AddSeconds(40), 0.1, 0.1, 0.1);
        Play(h, "b.exe", T0.AddMinutes(10), 0.1, 0.1, 0.1);
        Assert.Equal(3, h.Recent(T0.AddMinutes(11)).Count);
    }

    [Fact]
    public void AQuickAltTabIsNotASession()
    {
        var h = new LatencyHistory(null);
        Play(h, "a.exe", T0, 0.1, 0.1);
        h.Flush();
        Assert.Empty(h.Recent(T0.AddMinutes(1)));
    }

    [Fact]
    public void SurvivesARestartAndForgetsAfterSevenDays()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var h = new LatencyHistory(file);
            Play(h, "a.exe", T0, 0.1, 0.1, 0.1);
            h.Flush();
            var again = new LatencyHistory(file);
            again.Load();
            Assert.Single(again.Recent(T0.AddDays(6)));
            Assert.Empty(again.Recent(T0.AddDays(8)));
        }
        finally { File.Delete(file); }
    }
}

public class LatencyHistoryWithoutInputTests
{
    [Fact]
    public void AGamePlayedWithoutTouchingTheControllerIsNotASession()
    {
        var h = new LatencyHistory(null);
        var t = new DateTime(2026, 12, 22, 10, 27, 0);
        for (int i = 0; i < 6; i++) h.Add("a.exe", default, new LatencyStats("x", 9000, 1, 1, 1.4, 2.4, 0, 0), t.AddSeconds(10 * i));
        h.Flush();
        Assert.Empty(h.Recent(t.AddMinutes(2)));
    }
}
