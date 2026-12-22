using System.Diagnostics;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Timing;

namespace GameSirMacros.Core.Tests;

public class HelperClientTests
{
    [Fact]
    public void Unreachable_or_refused_helper_returns_null_quickly()
    {
        // A pipe nobody serves: the installed service is left alone (the test used to fill its log with refusals).
        using var c = new HelperClient(Microsoft.Extensions.Logging.Abstractions.NullLogger<HelperClient>.Instance, "GameSirMacros.Teste." + Guid.NewGuid().ToString("N"));
        var sw = Stopwatch.StartNew();
        Assert.Null(c.Send("ENABLE"));
        Assert.True(sw.ElapsedMilliseconds < 8000);
    }
}

public class PrecisionDelayTests
{
    [Fact]
    public void Waits_about_the_requested_time()
    {
        var d = new HighResolutionDelay();
        d.Wait(1, CancellationToken.None); // warm-up
        var sw = Stopwatch.StartNew();
        Assert.True(d.Wait(20, CancellationToken.None));
        Assert.InRange(sw.ElapsedMilliseconds, 18, 200);
    }

    [Fact]
    public void Cancellation_interrupts_the_wait()
    {
        var d = new HighResolutionDelay();
        using var cts = new CancellationTokenSource(30);
        var sw = Stopwatch.StartNew();
        Assert.False(d.Wait(5000, cts.Token));
        Assert.True(sw.ElapsedMilliseconds < 1000);
    }

    [Fact]
    public void Steady_state_waits_do_not_allocate()
    {
        var d = new HighResolutionDelay();
        var tok = CancellationToken.None;
        for (int i = 0; i < 5; i++) d.Wait(1, tok);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 50; i++) d.Wait(1, tok);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
