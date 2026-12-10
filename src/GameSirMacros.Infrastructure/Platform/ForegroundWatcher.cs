using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>
/// Reports the executable of the window in front (e.g. "eldenring.exe") when it changes. Woken by the WinEvent
/// EVENT_SYSTEM_FOREGROUND (out of context: no code in other processes) plus a slow safety poll every 15 s.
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
    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int obj, int child, uint thread, uint time);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr mod, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern int GetMessage(out MSG msg, IntPtr hwnd, uint min, uint max);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
    const uint EVENT_SYSTEM_FOREGROUND = 3, WINEVENT_OUTOFCONTEXT = 0, WM_QUIT = 0x12;
    const int SafetyPollMs = 15_000;
    WinEventProc? eventProc; // kept alive while hooked
    Thread? eventThread;
    uint eventThreadId;
    readonly object pollGate = new();
    uint lastPid; string? lastExe, lastPath;
    IntPtr lastHwnd;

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
            lastPid = pid; lastPath = sb.ToString(); lastExe = Path.GetFileName(lastPath).ToLowerInvariant();
            return lastExe;
        }
        finally { CloseHandle(h); }
    }

    /// <summary>The window in front now (pid, full path, handle), or null. Raised on any change of window, not only of executable.</summary>
    public ForegroundInfo? Info { get; private set; }
    /// <summary>Raised on a pool thread when the window in front changes (another window of the same app too).</summary>
    public event Action<ForegroundInfo>? WindowChanged;
    /// <summary>The agent's own process id (its windows are skipped entirely).</summary>
    public int OwnPid => ownPid;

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

    public void Start()
    {
        if (eventThread is not null) return;
        eventThread = new Thread(() =>
        {
            eventThreadId = GetCurrentThreadId();
            eventProc = (_, _, _, _, _, _, _) => Poll();
            var h = SetWinEventHook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND, IntPtr.Zero, eventProc, 0, 0, WINEVENT_OUTOFCONTEXT);
            if (h == IntPtr.Zero) { log.LogWarning("Aviso de janela em primeiro plano indisponível: verificando a cada 1 s"); timer.Change(0, 1000); return; }
            while (GetMessage(out _, IntPtr.Zero, 0, 0) > 0) { }
            UnhookWinEvent(h);
        }) { IsBackground = true, Name = "ForegroundEvents" };
        eventThread.Start();
        timer.Change(0, SafetyPollMs);
    }

    void Poll() { lock (pollGate) PollCore(); }

    /// <summary>Look at the window in front now (e.g. after resume from sleep).</summary>
    public void PollNow() => ThreadPool.QueueUserWorkItem(_ => Poll());

    void PollCore()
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
            if (hwnd != lastHwnd || Info?.Pid != pid)
            {
                lastHwnd = hwnd;
                Info = new ForegroundInfo(exe, lastPath, pid, hwnd);
                WindowChanged?.Invoke(Info);
            }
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

    public void Dispose()
    {
        timer.Dispose();
        if (eventThreadId != 0) PostThreadMessage(eventThreadId, WM_QUIT, IntPtr.Zero, IntPtr.Zero);
    }
}

/// <summary>The window in front: executable (lowercase), full path (null when it could not be read), process and handle.</summary>
public sealed record ForegroundInfo(string Exe, string? Path, uint Pid, IntPtr Hwnd);
