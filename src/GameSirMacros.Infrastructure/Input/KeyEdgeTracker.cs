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
/// Turns the hook's raw key events into clean press/release edges. Thread-safe. Keyboard auto-repeat arrives at
/// least every ~1 s (Windows' longest repeat delay), so a "down" for a key held silently for longer than
/// <c>staleMs</c> cannot be a repeat: it is a new press whose previous release never arrived. Without this a lost
/// key-up left the back button dead (every press looked like auto-repeat) and a held macro running.
/// </summary>
public sealed class KeyEdgeTracker(long staleMs = KeyEdgeTracker.DefaultStaleMs)
{
    public const long DefaultStaleMs = 1500;
    readonly Dictionary<int, long> held = new();
    public long LostReleases { get; private set; }

    public KeyEdge OnEvent(int vk, bool isDown, long nowMs)
    {
        lock (held)
        {
            if (isDown)
            {
                if (held.TryGetValue(vk, out var last))
                {
                    held[vk] = nowMs;
                    if (nowMs - last <= staleMs) return KeyEdge.None;
                    LostReleases++;
                    return KeyEdge.UpThenDown;
                }
                held[vk] = nowMs;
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
}
