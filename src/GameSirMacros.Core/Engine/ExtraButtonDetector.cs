namespace GameSirMacros.Core.Engine;

/// <summary>
/// Finds and follows a controller button that XInput does not report (the G7 Pro's Share) in the raw HID input
/// report. Learning: a bit that goes 1 for a while and back to 0, alone in a quiet byte, while no XInput button or
/// trigger changed, is a press of a button XInput does not know. After <c>hitsToLearn</c> such presses of the same
/// bit it is learned; from then on its edges are raised at once. Bits seen changing together with an XInput button
/// are marked as known and never learned. Thread-safe.
/// </summary>
public sealed class ExtraButtonDetector(int minHoldMs = 40, int maxHoldMs = 5000, int hitsToLearn = 2, int quietMs = 2000, int noisyChanges = 8)
{
    readonly object gate = new();
    byte[]? prev;
    long padChangedAt = long.MinValue / 2;
    int learned = -1;
    bool learnedDown;
    int cand = -1; long candDownAt; bool candDirty;
    readonly Dictionary<int, int> hits = new();
    readonly HashSet<int> known = new();
    int[] changes = Array.Empty<int>(), changesPrevWindow = Array.Empty<int>();
    long windowStart;

    /// <summary>byte*8 + bit of the learned button, or -1. Settable to restore a saved value.</summary>
    public int LearnedBit { get { lock (gate) return learned; } set { lock (gate) { learned = value; learnedDown = false; } } }
    /// <summary>The learned button was pressed (true) or released.</summary>
    public event Action<bool>? Edge;
    /// <summary>A button was learned (bit index).</summary>
    public event Action<int>? Learned;

    /// <summary>An XInput button or trigger changed at <paramref name="t"/> (ms).</summary>
    public void PadButtonsChanged(long t) { lock (gate) { padChangedAt = t; if (cand >= 0) candDirty = true; } }

    public void Report(ReadOnlySpan<byte> r, long t)
    {
        bool? edge = null; int newlyLearned = -1;
        lock (gate)
        {
            if (prev is null || prev.Length != r.Length)
            {
                prev = r.ToArray(); changes = new int[r.Length]; changesPrevWindow = new int[r.Length]; windowStart = t;
                return;
            }
            if (t - windowStart >= quietMs) { (changesPrevWindow, changes) = (changes, changesPrevWindow); Array.Clear(changes); windowStart = t; }
            if (learned >= 0)
            {
                if (learned / 8 < r.Length)
                {
                    bool now = ((r[learned / 8] >> (learned % 8)) & 1) != 0;
                    if (now != learnedDown) { learnedDown = now; edge = now; }
                }
            }
            else newlyLearned = Learn(r, t);
            r.CopyTo(prev);
        }
        if (edge is bool e) Edge?.Invoke(e);
        if (newlyLearned >= 0) Learned?.Invoke(newlyLearned);
    }

    int Learn(ReadOnlySpan<byte> r, long t)
    {
        bool padRecently = t - padChangedAt <= 30;
        int result = -1;
        for (int i = 0; i < r.Length; i++)
        {
            int x = r[i] ^ prev![i];
            if (x == 0) continue;
            changes[i]++;
            bool single = (x & (x - 1)) == 0;
            for (int b = 0; b < 8; b++)
            {
                if ((x & (1 << b)) == 0) continue;
                int bit = i * 8 + b;
                bool up = (r[i] & (1 << b)) != 0;
                if (padRecently && single) known.Add(bit); // moved together with an XInput button: not ours
                if (bit == cand)
                {
                    if (!up)
                    {
                        long held = t - candDownAt;
                        if (!candDirty && !padRecently && held >= minHoldMs && held <= maxHoldMs && !known.Contains(bit))
                        {
                            hits[bit] = hits.GetValueOrDefault(bit) + 1;
                            if (hits[bit] >= hitsToLearn) { learned = bit; learnedDown = false; result = bit; }
                        }
                        cand = -1;
                    }
                }
                else if (cand >= 0 && cand / 8 == i) candDirty = true; // something else moved in its byte
                else if (up && single && cand < 0 && !padRecently && !known.Contains(bit)
                         && changes[i] + changesPrevWindow[i] <= noisyChanges)
                { cand = bit; candDownAt = t; candDirty = false; }
            }
        }
        if (cand >= 0 && changes[cand / 8] + changesPrevWindow[cand / 8] > noisyChanges) cand = -1; // analog byte
        return result;
    }
}
