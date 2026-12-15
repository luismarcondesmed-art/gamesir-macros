namespace GameSirMacros.Infrastructure.Input;

/// <summary>What a raw key event means for the macro engine.</summary>
public enum KeyEdge
{
    /// <summary>Auto-repeat of a held key, or a release of a key that was not held.</summary>
    None,
    Down,
    Up,
    /// <summary>A press of a key we still believed held, after a silence no auto-repeat has: its release was lost
    /// (hook dropped by Windows, sleep, another program). Report a release first, then the new press.</summary>
    UpThenDown,
}

/// <summary>
/// Turns raw key events (from the hook and from Raw Input) into clean press/release edges. Thread-safe.
/// Keyboard auto-repeat arrives at least every ~1 s (Windows' longest repeat delay), so a "down" for a key held
/// silently for longer than <c>staleMs</c> cannot be a repeat: it is a new press whose previous release never arrived.
/// A key that already auto-repeated and then went silent for <see cref="RepeatSilenceMs"/> was released too
/// (repeats come every ≤ 400 ms at Windows' slowest rate): <see cref="StaleHeld"/> finds it without waiting for the
/// next press, so a held macro stops on its own. Keys that never repeat (sent by software) are never guessed released.
/// </summary>
public sealed class KeyEdgeTracker(long staleMs = KeyEdgeTracker.DefaultStaleMs)
{
    public const long DefaultStaleMs = 1500;
    public const long RepeatSilenceMs = 1000;
    struct Held { public long Last; public bool Repeating; }
    readonly Dictionary<int, Held> held = new();
    public long LostReleases { get; private set; }
    public long Repeats { get; private set; }

    public KeyEdge OnEvent(int vk, bool isDown, long nowMs)
    {
        lock (held)
        {
            if (isDown)
            {
                if (held.TryGetValue(vk, out var h))
                {
                    if (nowMs - h.Last <= staleMs)
                    {
                        held[vk] = new Held { Last = nowMs, Repeating = true };
                        Repeats++;
                        return KeyEdge.None;
                    }
                    held[vk] = new Held { Last = nowMs };
                    LostReleases++;
                    return KeyEdge.UpThenDown;
                }
                held[vk] = new Held { Last = nowMs };
                return KeyEdge.Down;
            }
            return held.Remove(vk) ? KeyEdge.Up : KeyEdge.None;
        }
    }

    public bool IsDown(int vk) { lock (held) return held.ContainsKey(vk); }

    /// <summary>Forgets the held keys matching <paramref name="which"/> and returns them (to report their release).</summary>
    public List<int> Release(Func<int, bool> which)
    {
        lock (held)
        {
            var gone = held.Keys.Where(which).ToList();
            foreach (var vk in gone) held.Remove(vk);
            return gone;
        }
    }

    /// <summary>Keys that were auto-repeating and then fell silent: their release was lost. They are forgotten and
    /// returned, to report the release now.</summary>
    public List<int> StaleHeld(long nowMs)
    {
        lock (held)
        {
            if (held.Count == 0) return [];
            var gone = held.Where(p => p.Value.Repeating && nowMs - p.Value.Last > RepeatSilenceMs).Select(p => p.Key).ToList();
            foreach (var vk in gone) { held.Remove(vk); LostReleases++; }
            return gone;
        }
    }
}
