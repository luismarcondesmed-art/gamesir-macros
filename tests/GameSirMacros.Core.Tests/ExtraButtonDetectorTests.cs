using GameSirMacros.Core.Engine;

namespace GameSirMacros.Core.Tests;

public class ExtraButtonDetectorTests
{
    static byte[] R(byte b12 = 0, byte b3 = 0x80) { var r = new byte[16]; r[3] = b3; r[12] = b12; return r; }

    [Fact]
    public void Learns_a_bit_pressed_alone_twice_then_raises_edges()
    {
        var d = new ExtraButtonDetector();
        var edges = new List<bool>(); int learned = -1;
        d.Edge += edges.Add; d.Learned += b => learned = b;
        d.Report(R(), 0);
        d.Report(R(0x04), 100); d.Report(R(), 250);   // Share press 1
        Assert.Equal(-1, learned);
        d.Report(R(0x04), 400); d.Report(R(), 520);   // press 2 → learned
        Assert.Equal(12 * 8 + 2, learned);
        d.Report(R(0x04), 700); d.Report(R(), 760);
        Assert.Equal(new[] { true, false }, edges);
    }

    [Fact]
    public void A_bit_that_moves_with_an_xinput_button_is_never_learned()
    {
        var d = new ExtraButtonDetector();
        d.Report(R(), 0);
        for (int k = 0; k < 4; k++)
        {
            long t = 100 + k * 300;
            d.PadButtonsChanged(t); d.Report(R(0x01), t + 2);     // A: XInput saw it too
            d.PadButtonsChanged(t + 100); d.Report(R(), t + 102);
        }
        Assert.Equal(-1, d.LearnedBit);
    }

    [Fact]
    public void Noisy_analog_byte_is_ignored()
    {
        var d = new ExtraButtonDetector();
        d.Report(R(), 0);
        byte v = 0x80;
        for (int k = 1; k <= 60; k++) { v ^= (byte)(k % 2 == 0 ? 0x01 : 0x03); d.Report(R(0, v), k * 50); }
        Assert.Equal(-1, d.LearnedBit);
    }

    [Fact]
    public void Too_short_blips_do_not_count()
    {
        var d = new ExtraButtonDetector();
        d.Report(R(), 0);
        for (int k = 0; k < 5; k++) { d.Report(R(0x10), 100 + k * 200); d.Report(R(), 105 + k * 200); }
        Assert.Equal(-1, d.LearnedBit);
    }

    [Fact]
    public void Restored_bit_works_without_learning()
    {
        var d = new ExtraButtonDetector { LearnedBit = 12 * 8 + 2 };
        var edges = new List<bool>(); d.Edge += edges.Add;
        d.Report(R(), 0); d.Report(R(0x04), 10); d.Report(R(), 20);
        Assert.Equal(new[] { true, false }, edges);
    }
}
