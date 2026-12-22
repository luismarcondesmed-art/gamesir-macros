using System.Diagnostics;
using System.Runtime.InteropServices;

namespace GameSirMacros.Infrastructure.Helper;

/// <summary>
/// Service side of the agent watchdog. The agent keeps a pipe open to the service for its whole life and says "BYE"
/// before an intentional exit (tray, update, Windows signing out). A connection that drops without "BYE" is a
/// crash (or a kill): after 5 s the agent is started again in that user's session with <c>--recovered</c>, at
/// most 3 times in 5 minutes; past that it stops and only logs. Never while Windows is shutting down, right after a
/// sign-out, while an installer runs, or when the agent is already running there.
/// </summary>
public sealed class AgentRelauncher(string agentExe, Action<string> log)
{
    public const int MaxRestarts = 3;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(5), Delay = TimeSpan.FromSeconds(5);
    readonly Queue<DateTime> restarts = new();
    readonly object gate = new();
    DateTime lastSessionEnd = DateTime.MinValue;
    bool gaveUpLogged;
    volatile bool stopping;

    public void Stop() => stopping = true;
    public void SessionEnded() { lock (gate) lastSessionEnd = DateTime.UtcNow; }

    /// <summary>Pure rate limit (tests): may a restart happen at <paramref name="now"/>? Records it when yes.</summary>
    public bool TryReserve(DateTime now)
    {
        lock (gate)
        {
            while (restarts.Count > 0 && now - restarts.Peek() > Window) restarts.Dequeue();
            if (restarts.Count >= MaxRestarts) return false;
            restarts.Enqueue(now);
            gaveUpLogged = false;
            return true;
        }
    }

    public void ConnectionLost(uint sessionId, string who)
    {
        if (stopping) return;
        log($"Agente ({who}) caiu sem avisar: reabrindo em {Delay.TotalSeconds:0} s se nada impedir");
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Thread.Sleep(Delay);
            try { Relaunch(sessionId); }
            catch (Exception ex) { log("Falha ao reabrir o agente: " + ex.Message); }
        });
    }

    void Relaunch(uint sessionId) => Launch(sessionId, "--recovered", reserve: true);

    /// <summary>Opens the agent in that session now (after an update), without counting it as a crash restart.</summary>
    public void LaunchNow(uint sessionId, string args) => Launch(sessionId, args, reserve: false);

    void Launch(uint sessionId, string args, bool reserve)
    {
        string? why = stopping ? "serviço parando"
            : GetSystemMetrics(SM_SHUTTINGDOWN) != 0 ? "Windows desligando"
            : DateTime.UtcNow - lastSessionEnd < TimeSpan.FromMinutes(2) ? "sessão encerrada há pouco"
            : reserve && InstallerRunning() ? "instalador em andamento"
            : !File.Exists(agentExe) ? "agente não encontrado"
            : AgentRunning(sessionId) ? "agente já está rodando"
            : !SessionActive(sessionId) ? "sessão do usuário não está ativa"
            : null;
        if (why is not null) { log($"Agente não reaberto: {why}"); return; }
        if (reserve && !TryReserve(DateTime.UtcNow))
        {
            lock (gate) { if (gaveUpLogged) return; gaveUpLogged = true; }
            log($"Agente caiu {MaxRestarts} vezes em {Window.TotalMinutes:0} minutos: não será reaberto automaticamente até a próxima vez que o usuário abrir o app");
            return;
        }
        if (!WTSQueryUserToken(sessionId, out var token)) { log($"Agente não reaberto: sem token da sessão {sessionId} (Win32 {Marshal.GetLastWin32Error()})"); return; }
        IntPtr env = IntPtr.Zero;
        try
        {
            CreateEnvironmentBlock(out env, token, false);
            var si = new STARTUPINFO { cb = Marshal.SizeOf<STARTUPINFO>(), lpDesktop = @"winsta0\default" };
            var cmd = $"\"{agentExe}\" {args}";
            if (!CreateProcessAsUser(token, agentExe, cmd, IntPtr.Zero, IntPtr.Zero, false, CREATE_UNICODE_ENVIRONMENT, env, Path.GetDirectoryName(agentExe), ref si, out var pi))
            {
                log($"Falha ao reabrir o agente (Win32 {Marshal.GetLastWin32Error()})");
                return;
            }
            CloseHandle(pi.hThread); CloseHandle(pi.hProcess);
            log($"Agente reaberto na sessão {sessionId} (pid {pi.dwProcessId})");
        }
        finally
        {
            if (env != IntPtr.Zero) DestroyEnvironmentBlock(env);
            CloseHandle(token);
        }
    }

    public static bool InstallerRunning()
    {
        try { if (Mutex.TryOpenExisting(@"Global\_MSIExecute", out var m)) { m.Dispose(); return true; } }
        catch (UnauthorizedAccessException) { return true; } // exists but not ours to open: an install is running
        return false;
    }

    bool AgentRunning(uint sessionId)
    {
        var name = Path.GetFileNameWithoutExtension(agentExe);
        foreach (var p in Process.GetProcessesByName(name))
            using (p) if ((uint)p.SessionId == sessionId) return true;
        return false;
    }

    static bool SessionActive(uint sessionId)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, sessionId, WTSConnectState, out var buf, out _)) return false;
        try { return Marshal.ReadInt32(buf) == 0 /* WTSActive */; }
        finally { WTSFreeMemory(buf); }
    }

    public static uint SessionOf(uint pid) => ProcessIdToSessionId(pid, out var sid) ? sid : uint.MaxValue;

    const int SM_SHUTTINGDOWN = 0x2000, WTSConnectState = 8;
    const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string? lpReserved; public string? lpDesktop; public string? lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public uint dwProcessId, dwThreadId; }

    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQueryUserToken(uint sessionId, out IntPtr token);
    [DllImport("wtsapi32.dll", SetLastError = true)] static extern bool WTSQuerySessionInformation(IntPtr server, uint sessionId, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")] static extern void WTSFreeMemory(IntPtr memory);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool CreateEnvironmentBlock(out IntPtr env, IntPtr token, bool inherit);
    [DllImport("userenv.dll", SetLastError = true)] static extern bool DestroyEnvironmentBlock(IntPtr env);
    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern bool CreateProcessAsUser(IntPtr token, string app, string cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags, IntPtr env, string? dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll")] static extern bool ProcessIdToSessionId(uint pid, out uint sessionId);
}
