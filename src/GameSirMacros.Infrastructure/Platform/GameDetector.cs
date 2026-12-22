using System.Diagnostics;
using System.Runtime.InteropServices;
using GameSirMacros.Core.Domain;
using GameSirMacros.Core.Engine;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>Whether macros may run now, and why.</summary>
/// <param name="Active">A game (or the app's own window, for testing) is in front.</param>
/// <param name="Exe">Executable in front while active.</param>
/// <param name="Name">Friendly name ("ELDEN RING") while active.</param>
/// <param name="Reason">What decided it (pt-BR).</param>
/// <param name="Testing">Active because the GameSir Macros window is in front (editor tests).</param>
public sealed record GameStatus(bool Active, string? Exe, string? Name, string? Reason, bool Testing)
{
    public static readonly GameStatus None = new(false, null, null, null, false);
}

/// <summary>
/// Recognises the game in front: on every foreground change (WinEvent hook, no polling while nothing changes) it
/// gathers cheap signals about the app — user lists, per-game profiles, game libraries, Windows Game Bar, loaded
/// graphics/controller modules, full screen — and scores them (<see cref="GameScoring"/>). The result is debounced
/// (<see cref="GameGate"/>) so alt-tab and loading screens do not flip macros on and off. Undecided apps are looked at
/// again for a while (a game loads Direct3D and goes full screen after its window appears). Every decision is logged
/// with the signals that fired.
/// </summary>
public sealed class GameDetector : IDisposable
{
    const string OwnWindowExe = "gamesirmacros.exe";
    const int RecheckFastMs = 2000, RecheckFastFor = 20_000, RecheckSlowMs = 10_000;

    readonly ForegroundWatcher foreground;
    readonly Func<AppSettings> settings;
    readonly GameLibraries libraries;
    readonly ILogger log;
    readonly object gate = new();
    readonly GameGate gameGate = new();
    readonly Timer timer;
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Dictionary<uint, ModuleInfo> modules = new();
    readonly Dictionary<string, string> names = new(StringComparer.OrdinalIgnoreCase);
    ForegroundInfo? current;
    long currentSince;
    string? lastLogged;
    // 5.0-b: the verdict of each app is logged once; alt-tabbing between the same apps no longer repeats it (it was ~17% of the log)
    readonly Dictionary<string, string> loggedByExe = new(StringComparer.OrdinalIgnoreCase);
    GameVerdict? currentVerdict;

    sealed record ModuleInfo(bool? Graphics, bool? Controller, long ReadAt);

    public GameDetector(ForegroundWatcher foreground, Func<AppSettings> settings, ILogger log)
    {
        this.foreground = foreground; this.settings = settings; this.log = log;
        libraries = new GameLibraries(log);
        timer = new Timer(_ => Tick(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public GameStatus Status { get; private set; } = GameStatus.None;
    /// <summary>Last app the user was in that could be a game (not the shell, not this app): target of "always / never a game".</summary>
    public string? CandidateExe { get; private set; }
    /// <summary>Verdict for <see cref="CandidateExe"/> ("Jogo: biblioteca Steam" / "Não é jogo: …").</summary>
    public string? CandidateVerdict { get; private set; }
    /// <summary>Raised on a pool thread when <see cref="Status"/> changes.</summary>
    public event Action<GameStatus>? StatusChanged;

    public void Start()
    {
        foreground.WindowChanged += OnWindow;
        if (foreground.Info is { } f) OnWindow(f);
        ThreadPool.QueueUserWorkItem(_ => libraries.LibraryOf(@"C:\")); // build the library index off the start-up path
    }

    void OnWindow(ForegroundInfo f)
    {
        lock (gate)
        {
            if (GameScoring.IsNeutral(f.Exe)) return; // Start, search, Game Bar over the game: keep the state
            if (current?.Hwnd != f.Hwnd || current?.Pid != f.Pid) currentSince = clock.ElapsedMilliseconds;
            current = f;
            Evaluate("janela em primeiro plano");
        }
    }

    /// <summary>A user rule or a profile's games changed: decide again now, without the debounce for the app in front.</summary>
    public void Reevaluate(string why)
    {
        lock (gate)
        {
            if (current is null) return;
            lastLogged = null;
            Evaluate(why, immediate: true);
        }
    }

    void Tick()
    {
        lock (gate) { if (current is not null) Evaluate(null); }
    }

    /// <summary>Called under the lock.</summary>
    void Evaluate(string? why, bool immediate = false)
    {
        var f = current!;
        long now = clock.ElapsedMilliseconds;
        bool isGame;
        string reason;
        bool final;
        bool testing = f.Exe.Equals(OwnWindowExe, StringComparison.OrdinalIgnoreCase);
        if (testing)
        {
            // The app's own window: macros stay usable so the editor's tests and the live view work.
            isGame = true; reason = "janela do GameSir Macros (testes)"; final = true;
        }
        else
        {
            var signals = Gather(f);
            var v = GameScoring.Evaluate(signals);
            currentVerdict = v;
            isGame = v.IsGame; reason = v.Reason; final = v.Final;
            // Any app but the desktop can be the target of "always / never a game" (a browser running cloud gaming, an emulator…).
            if (!signals.IsSelf && !f.Exe.Equals("explorer.exe", StringComparison.OrdinalIgnoreCase))
            {
                CandidateExe = f.Exe;
                CandidateVerdict = (isGame ? "Jogo: " : "Não é jogo: ") + reason;
            }
            var line = $"{f.Exe}|{isGame}|{reason}";
            if (line != lastLogged && (immediate || !loggedByExe.TryGetValue(f.Exe, out var seen) || seen != line))
            {
                lastLogged = line;
                if (loggedByExe.Count > 500) loggedByExe.Clear();
                loggedByExe[f.Exe] = line;
                log.LogInformation("Jogo? {Exe}: {Verdict} — {Reason} [regra {Rule}, perfil {Profile}, biblioteca {Lib}, Game Bar {Bar}, gráficos {Gfx}, controle {Pad}, tela cheia {Full}]{Why}",
                    f.Exe, isGame ? "sim" : "não", reason, signals.UserRule switch { true => "sempre", false => "nunca", _ => "—" }, signals.Profile ?? "—",
                    signals.Library ?? "—", signals.KnownByWindows ? "sim" : "não", YesNo(signals.GraphicsModules), YesNo(signals.ControllerModules),
                    signals.FullScreen ? "sim" : "não", why is null ? "" : " (" + why + ")");
            }
        }

        string? name = isGame ? (testing ? "GameSir Macros" : NameOf(f)) : null;
        bool changed;
        if (immediate) { changed = gameGate.Active != isGame || gameGate.Game != (isGame ? f.Exe : null); gameGate.Force(isGame, f.Exe, reason); }
        else changed = gameGate.Update(now, isGame, f.Exe, reason);
        if (changed) Publish(gameGate.Active ? new GameStatus(true, gameGate.Game, name, gameGate.Reason, testing) : GameStatus.None, f.Exe);

        // Next look: when a pending change matures, or again soon while the app may still be loading.
        long? next = null;
        if (gameGate.DueAt is long due) next = Math.Max(1, due - now + 5);
        if (!final && !isGame)
        {
            long again = now - currentSince < RecheckFastFor ? RecheckFastMs : RecheckSlowMs;
            next = next is long n ? Math.Min(n, again) : again;
        }
        timer.Change(next ?? Timeout.Infinite, Timeout.Infinite);
    }

    void Publish(GameStatus s, string exe)
    {
        Status = s;
        if (s.Active) log.LogInformation("{Kind}: {Name} ({Exe}) — {Reason}. Macros e teclas do Nexus ativas", s.Testing ? "Modo de teste" : "Jogo detectado", s.Name, s.Exe, s.Reason);
        else log.LogInformation("Nenhum jogo em primeiro plano ({Exe}): macros em espera, teclas do Nexus liberadas para o Windows", exe);
        var handler = StatusChanged;
        if (handler is not null) ThreadPool.QueueUserWorkItem(_ => handler(s));
    }

    static string YesNo(bool? b) => b switch { true => "sim", false => "não", _ => "?" };

    GameSignals Gather(ForegroundInfo f)
    {
        var s = settings();
        var rule = s.GameDetection.RuleFor(f.Exe);
        var profile = s.ProfileForGame(f.Exe) is int p ? s.Profiles[p].Name : null;
        bool self = f.Exe.StartsWith("gamesirmacros", StringComparison.OrdinalIgnoreCase);
        // Cheap signals first; the expensive ones are skipped once something decisive is known.
        if (rule is not null || self || profile is not null || GameScoring.IsKnownNonGame(f.Exe))
            return new GameSignals { Exe = f.Exe, Path = f.Path, IsSelf = self, UserRule = rule, Profile = profile };
        var lib = libraries.LibraryOf(f.Path);
        bool known = lib is null && libraries.KnownByWindows(f.Path);
        var m = lib is null && !known ? Modules(f.Pid) : new ModuleInfo(null, null, 0);
        return new GameSignals
        {
            Exe = f.Exe, Path = f.Path, Library = lib, KnownByWindows = known,
            GraphicsModules = m.Graphics, ControllerModules = m.Controller, FullScreen = lib is null && !known && Native.CoversMonitor(f.Hwnd),
        };
    }

    string NameOf(ForegroundInfo f)
    {
        if (names.TryGetValue(f.Exe, out var n)) return n;
        n = GameLibraries.TitleFromPath(f.Path) ?? "";
        if (n.Length == 0 && f.Path is not null)
            try
            {
                var vi = FileVersionInfo.GetVersionInfo(f.Path);
                n = new[] { vi.FileDescription, vi.ProductName }.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x) && x.Length <= 60)?.Trim() ?? "";
            }
            catch { /* protected or gone */ }
        if (n.Length == 0) n = Path.GetFileNameWithoutExtension(f.Exe);
        names[f.Exe] = n;
        return n;
    }

    /// <summary>Loaded modules of the process, cached per pid (a positive answer forever, a negative one for a moment).</summary>
    ModuleInfo Modules(uint pid)
    {
        long now = clock.ElapsedMilliseconds;
        if (modules.TryGetValue(pid, out var m))
        {
            if (m.Graphics is null && m.Controller is null) return m; // protected process: it will not let us look later either
            if (m.Graphics == true && m.Controller == true) return m;
            if (now - m.ReadAt < RecheckFastMs - 200) return m;
        }
        var (g, c) = Native.ReadModules(pid);
        if (m is not null) { g = g == true || m.Graphics == true ? true : g; c = c == true || m.Controller == true ? true : c; }
        if (modules.Count > 64) modules.Clear();
        return modules[pid] = new ModuleInfo(g, c, now);
    }

    public void Dispose()
    {
        foreground.WindowChanged -= OnWindow;
        timer.Dispose();
    }

    static class Native
    {
        const uint TH32CS_SNAPMODULE = 0x8, TH32CS_SNAPMODULE32 = 0x10;
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct MODULEENTRY32W
        {
            public uint dwSize, th32ModuleID, th32ProcessID, GlblcntUsage, ProccntUsage;
            public IntPtr modBaseAddr; public uint modBaseSize; public IntPtr hModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szModule;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExePath;
        }
        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Module32FirstW(IntPtr snap, ref MODULEENTRY32W e);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool Module32NextW(IntPtr snap, ref MODULEENTRY32W e);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

        static readonly HashSet<string> Graphics = new(StringComparer.OrdinalIgnoreCase)
            { "d3d9.dll", "d3d10.dll", "d3d10_1.dll", "d3d11.dll", "d3d12.dll", "vulkan-1.dll", "opengl32.dll" };
        static readonly HashSet<string> Controller = new(StringComparer.OrdinalIgnoreCase)
            { "xinput1_4.dll", "xinput1_3.dll", "xinput1_2.dll", "xinput1_1.dll", "xinput9_1_0.dll", "gameinput.dll", "dinput8.dll", "dinput.dll", "windows.gaming.input.dll", "sdl2.dll", "sdl3.dll" };

        /// <summary>(graphics, controller) modules loaded; nulls when the process does not let us look (anti-cheat, elevated).</summary>
        public static (bool?, bool?) ReadModules(uint pid)
        {
            var snap = CreateToolhelp32Snapshot(TH32CS_SNAPMODULE | TH32CS_SNAPMODULE32, pid);
            if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return (null, null);
            try
            {
                bool g = false, c = false;
                var e = new MODULEENTRY32W { dwSize = (uint)Marshal.SizeOf<MODULEENTRY32W>() };
                for (bool ok = Module32FirstW(snap, ref e); ok && !(g && c); ok = Module32NextW(snap, ref e))
                {
                    g |= Graphics.Contains(e.szModule);
                    c |= Controller.Contains(e.szModule);
                }
                return (g, c);
            }
            finally { CloseHandle(snap); }
        }

        [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
        [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
        [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);

        /// <summary>The window covers its whole monitor (exclusive or borderless full screen).</summary>
        public static bool CoversMonitor(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindowVisible(hwnd) || !GetWindowRect(hwnd, out var r)) return false;
            var mon = MonitorFromWindow(hwnd, 2 /* nearest */);
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (mon == IntPtr.Zero || !GetMonitorInfo(mon, ref mi)) return false;
            var m = mi.rcMonitor;
            return r.Left <= m.Left && r.Top <= m.Top && r.Right >= m.Right && r.Bottom >= m.Bottom;
        }
    }
}
