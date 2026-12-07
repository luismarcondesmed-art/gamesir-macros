using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>
/// Reports the executable of the window in front (e.g. "eldenring.exe") once per second, only when it
/// changes. Uses WinEvent EVENT_SYSTEM_FOREGROUND plus a slow safety poll; no hooks into other processes.
/// Also keeps the last few apps seen, so the window can offer "add the game that is open".
/// </summary>
public sealed class ForegroundWatcher : IDisposable
{
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, System.Text.StringBuilder name, ref int size);
    const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    uint lastPid; string? lastExe;

    /// <summary>Executable name with the least access Windows allows (query-limited, closed at once), cached per pid.</summary>
    string? ExeOf(uint pid)
    {
        if (pid == lastPid) return lastExe;
        var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new System.Text.StringBuilder(1024); int size = sb.Capacity;
            if (!QueryFullProcessImageName(h, 0, sb, ref size)) return null;
            lastPid = pid; lastExe = Path.GetFileName(sb.ToString()).ToLowerInvariant();
            return lastExe;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>Never offered as games.</summary>
    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer.exe", "searchhost.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe", "textinputhost.exe",
        "applicationframehost.exe", "lockapp.exe", "systemsettings.exe", "taskmgr.exe", "gamesirmacros.exe",
        "gamesirmacros.agent.exe", "dwm.exe", "gamebar.exe", "gamebarftserver.exe", "xboxpcapp.exe", "steamwebhelper.exe", "idle.exe",
    };

    readonly ILogger log;
    readonly Timer timer;
    readonly object gate = new();
    readonly LinkedList<string> recent = new();
    int ownPid = Environment.ProcessId;

    public ForegroundWatcher(ILogger log)
    {
        this.log = log;
        timer = new Timer(_ => Poll(), null, Timeout.Infinite, Timeout.Infinite);
    }

    /// <summary>Executable in front (lowercase, with .exe), or null when unknown.</summary>
    public string? Current { get; private set; }
    /// <summary>Raised on a pool thread when <see cref="Current"/> changes.</summary>
    public event Action<string?>? Changed;

    public IReadOnlyList<string> Recent { get { lock (gate) return recent.ToList(); } }

    /// <summary>Shell, store, overlay and our own apps: never treated as games.</summary>
    public static bool IsIgnored(string? exe) => exe is null || Ignored.Contains(exe);

    public void Start() => timer.Change(0, 1000);

    void Poll()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid == 0 || pid == ownPid) return;
            string? exe;
            exe = ExeOf(pid);
            if (exe is null) return; // process gone or protected
            if (exe == Current) return;
            Current = exe;
            if (!Ignored.Contains(exe))
                lock (gate)
                {
                    recent.Remove(exe);
                    recent.AddFirst(exe);
                    while (recent.Count > 12) recent.RemoveLast();
                }
            log.LogDebug("Janela em primeiro plano: {Exe}", exe);
            Changed?.Invoke(exe);
        }
        catch (Exception ex) { log.LogDebug(ex, "Falha lendo a janela em primeiro plano"); }
    }

    public void Dispose() => timer.Dispose();
}
