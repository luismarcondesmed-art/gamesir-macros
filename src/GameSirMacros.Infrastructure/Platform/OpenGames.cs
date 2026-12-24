using System.Diagnostics;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>
/// Games seen in front that are still running, even when another window (this app's, for one) is in front now.
/// An update stops hiding the physical controller for about 20 s, and a game open at that moment grabs it and keeps
/// reading it, defects included (24/12: ghost RB back in the game after updating with it open). So the update waits.
/// </summary>
public sealed class OpenGames(Func<string, bool>? isRunning = null)
{
    const int CacheMs = 1000;
    readonly Func<string, bool> isRunning = isRunning ?? Running;
    readonly Dictionary<string, string> seen = new(StringComparer.OrdinalIgnoreCase); // exe → name shown
    long checkedAt = long.MinValue / 2;
    string? current;

    public void Saw(GameStatus s)
    {
        if (!s.Active || s.Testing || string.IsNullOrEmpty(s.Exe)) return;
        lock (seen) { seen[s.Exe] = s.Name ?? s.Exe; checkedAt = long.MinValue / 2; }
    }

    /// <summary>Name of a game still open, or null. Looks at the processes at most once a second.</summary>
    public string? Current(long nowMs)
    {
        lock (seen)
        {
            if (seen.Count == 0) return null;
            if (nowMs - checkedAt < CacheMs) return current;
            checkedAt = nowMs;
            foreach (var exe in seen.Keys.Where(e => !isRunning(e)).ToList()) seen.Remove(exe);
            return current = seen.Values.FirstOrDefault();
        }
    }

    static bool Running(string exe)
    {
        var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }
}
