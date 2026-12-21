using GameSirMacros.Core.Engine;
using Xunit;

namespace GameSirMacros.Core.Tests;

public class LatencyTraceTests
{
    [Fact]
    public void Percentiles_max_and_spikes_come_from_the_window_and_reset()
    {
        var m = new LatencyMetric("teste", spikeMs: 5);
        for (int i = 0; i < 98; i++) m.Record(100);   // 0.1 ms
        m.Record(4_000);                               // 4 ms, not a spike
        m.Record(20_000);                              // 20 ms spike, past the histogram range
        var s = m.Snapshot();
        Assert.Equal(100, s.Count);
        Assert.Equal(0.125, s.P50Ms, 3);               // upper bound of the 100–125 µs bucket
        Assert.Equal(4.025, s.P99Ms, 3);
        Assert.Equal(20.0, s.MaxMs, 3);
        Assert.Equal(1, s.Spikes);
        Assert.Equal(0, m.Snapshot().Count);
    }
}
