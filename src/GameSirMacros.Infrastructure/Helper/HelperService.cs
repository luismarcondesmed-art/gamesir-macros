using System.ComponentModel;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.ServiceProcess;
using System.Text;
using GameSirMacros.Infrastructure.Native;

namespace GameSirMacros.Infrastructure.Helper;

/// <summary>
/// "GameSir Macros Helper" Windows service (LocalSystem; GameSirMacros.Helper.exe, registered by the
/// MSI, installed in Program Files). It owns HidHide so the user never has to:
/// <list type="bullet">
/// <item>on start: cloak OFF, whitelist the installed background agent (and drop stale GameSirMacros paths);</item>
/// <item>cloak ON only while the installed app holds an open pipe connection and asked for it
/// (it does so while running with macros enabled and the virtual pad connected);</item>
/// <item>cloak OFF the moment that connection drops (app exit or crash), on DISABLE, on logoff,
/// on shutdown and when the service stops or is uninstalled.</item>
/// </list>
/// Only the installed agent (GameSirMacros.Agent.exe next to the service exe) may talk to it.
/// </summary>
public sealed class HelperService : ServiceBase
{
    public const string Name = "GameSirMacrosHelper";
    public const string DisplayNameText = "GameSir Macros Helper";
    public const string PipeName = "GameSirMacros.Helper.v1";
    public const string ServiceArg = "--service";
    public const string CleanupArg = "--cleanup";
    public const string AgentExeName = "GameSirMacros.Agent.exe";

    static readonly string LogFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GameSirMacros", "helper.log");

    readonly object gate = new();
    readonly CancellationTokenSource cts = new();
    readonly string appExe = Path.Combine(AppContext.BaseDirectory, AgentExeName);
    Thread? acceptThread;
    object? owner;          // connection that currently wants cloaking
    bool cloakOn;
    string lastError = "";
    readonly AgentRelauncher relauncher;
    readonly HelperUpdater updater;

    public HelperService()
    {
        relauncher = new AgentRelauncher(appExe, Log);
        updater = new HelperUpdater(relauncher, Log);
        ServiceName = Name;
        CanStop = true;
        CanShutdown = true;
        CanHandleSessionChangeEvent = true;
        AutoLog = false;
    }

    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            var fi = new FileInfo(LogFile);
            if (fi.Exists && fi.Length > 2_000_000) File.Move(LogFile, LogFile + ".old", true);
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    protected override void OnStart(string[] args)
    {
        Log($"==== Serviço iniciado (app: {appExe}) ====");
        // Never inherit a stuck cloak (crash, power loss, older versions).
        SetCloak(false, "início do serviço", force: true);
        ThreadPool.QueueUserWorkItem(_ => Configure("início do serviço"));
        acceptThread = new Thread(AcceptLoop) { IsBackground = true, Name = "HelperPipe" };
        acceptThread.Start();
        updater.ResumeAfterUpdate(); // reopens the app when an update just replaced this service
    }

    /// <summary>Diagnostics: runs the helper in the current (unelevated) process until killed.</summary>
    public void RunInProcess() { OnStart(Array.Empty<string>()); Thread.Sleep(Timeout.Infinite); }

    protected override void OnStop() { relauncher.Stop(); SetCloak(false, "serviço parado", force: true); cts.Cancel(); Log("==== Serviço parado ===="); }
    protected override void OnShutdown() { relauncher.Stop(); SetCloak(false, "Windows desligando", force: true); cts.Cancel(); }

    protected override void OnSessionChange(SessionChangeDescription d)
    {
        if (d.Reason is SessionChangeReason.SessionLogoff or SessionChangeReason.ConsoleDisconnect)
        {
            relauncher.SessionEnded();
            lock (gate) { owner = null; SetCloak(false, "sessão encerrada (" + d.Reason + ")"); }
        }
    }

    /// <summary>Whitelists the installed app, removes stale copies and marks the GameSir gamepad(s) as hidden.</summary>
    void Configure(string why)
    {
        var cli = HidHideCli.Find();
        if (cli is null) { lastError = "HidHide não instalado"; Log("Configurar: HidHide não instalado"); return; }
        try
        {
            Cli(cli, $"--app-reg \"{appExe}\"");
            var (_, list) = HidHideCli.Run(cli, "--app-list");
            foreach (var path in RegisteredApps(list))
            {
                if (!IsOurs(path)) continue;
                if (string.Equals(path, appExe, StringComparison.OrdinalIgnoreCase)) continue;
                Cli(cli, $"--app-unreg \"{path}\""); // stale copy (old dist folder, per-user install…)
            }
            foreach (var pad in PadsToHide(Win32.PresentDeviceIds("HID")))
                if (Cli(cli, $"--dev-hide \"{pad}\"").Item1 == 0) lock (hidden) hidden.Add(pad);
            Log($"Configuração concluída ({why})");
        }
        catch (Exception ex) { lastError = ex.Message; Log("Erro ao configurar: " + ex); }
    }

    readonly HashSet<string> hidden = new(StringComparer.OrdinalIgnoreCase); // marked in HidHide since the service started

    /// <summary>The GameSir gamepad in PC mode. Never the Xbox-mode device (109B/109C): the game reads that one directly.</summary>
    internal static IEnumerable<string> PadsToHide(IEnumerable<string> hidIds) => hidIds.Where(id =>
        id.Contains("VID_3537", StringComparison.OrdinalIgnoreCase) && id.Contains("IG_", StringComparison.OrdinalIgnoreCase)
        && !id.Contains("PID_109B", StringComparison.OrdinalIgnoreCase) && !id.Contains("PID_109C", StringComparison.OrdinalIgnoreCase));

    /// <summary>Executable paths in HidHideCLI --app-list output. Its quoting is not consistent (a whole line
    /// can be wrapped in quotes, which made the old quote-pair match return "app-reg "C:\..."), so this matches
    /// drive-rooted .exe paths instead.</summary>
    internal static IEnumerable<string> RegisteredApps(string list) =>
        System.Text.RegularExpressions.Regex.Matches(list, @"[A-Za-z]:\\[^""\r\n]*?\.exe", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            .Select(m => m.Value.Trim()).Distinct(StringComparer.OrdinalIgnoreCase);

    static bool IsOurs(string path)
    {
        var f = Path.GetFileName(path);
        return f.StartsWith("GameSirMacros", StringComparison.OrdinalIgnoreCase) && f.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>MSI uninstall (runs as SYSTEM): never leave the controller hidden, drop our whitelist entries.</summary>
    public static int Cleanup()
    {
        Log("==== Limpeza da desinstalação ====");
        var cli = HidHideCli.Find();
        if (cli is null) return 0;
        Cli(cli, "--cloak-off");
        var (_, list) = HidHideCli.Run(cli, "--app-list");
        foreach (var path in RegisteredApps(list))
            if (IsOurs(path)) Cli(cli, $"--app-unreg \"{path}\"");
        return 0;
    }

    void SetCloak(bool on, string reason, bool force = false)
    {
        lock (gate)
        {
            if (!force && on == cloakOn) return;
            var cli = HidHideCli.Find();
            if (cli is null) { cloakOn = false; lastError = "HidHide não instalado"; return; }
            var (code, _) = Cli(cli, on ? "--cloak-on" : "--cloak-off");
            if (code == 0) { cloakOn = on; lastError = ""; Log($"Ocultação {(on ? "LIGADA" : "DESLIGADA")} ({reason})"); }
            else lastError = $"HidHideCLI retornou {code}";
        }
    }

    static (int, string) Cli(string cli, string args)
    {
        var r = HidHideCli.Run(cli, args);
        Log($"HidHideCLI {args} → {r.Code} {r.Output.Replace(Environment.NewLine, " | ")}");
        return r;
    }

    int pipeErrors;

    void AcceptLoop()
    {
        while (!cts.IsCancellationRequested)
        {
            NamedPipeServerStream? pipe = null;
            try
            {
                var sec = new PipeSecurity();
                sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), PipeAccessRights.FullControl, AccessControlType.Allow));
                sec.AddAccessRule(new PipeAccessRule(WindowsIdentity.GetCurrent().User!, PipeAccessRights.FullControl, AccessControlType.Allow)); // service account (SYSTEM) or test runner
                sec.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.InteractiveSid, null), PipeAccessRights.ReadWrite, AccessControlType.Allow));
                pipe = NamedPipeServerStreamAcl.Create(PipeName, PipeDirection.InOut, 4, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 0, sec);
                pipe.WaitForConnectionAsync(cts.Token).GetAwaiter().GetResult();
                var p = pipe; pipe = null;
                new Thread(() => Serve(p)) { IsBackground = true, Name = "HelperClient" }.Start();
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex)
            {
                pipe?.Dispose();
                // A stale helper may still own the pipe name: back off instead of logging every 0.5 s.
                pipeErrors++;
                if (pipeErrors == 1 || pipeErrors % 30 == 0) Log($"Erro no pipe ({pipeErrors}x): " + ex.Message);
                Thread.Sleep(Math.Min(500 * pipeErrors, 10_000));
                continue;
            }
            pipeErrors = 0;
        }
    }

    /// <summary>Agent processes that announced an intentional exit (pid -> when). Pids are reused, so entries expire.</summary>
    readonly Dictionary<uint, DateTime> saidBye = new();
    void PruneBye()
    {
        var old = DateTime.UtcNow - TimeSpan.FromMinutes(1);
        foreach (var k in saidBye.Where(kv => kv.Value < old).Select(kv => kv.Key).ToList()) saidBye.Remove(k);
    }

    void Serve(NamedPipeServerStream pipe)
    {
        var me = new object();
        string who = "?";
        bool agent = false, bye = false;
        uint session = uint.MaxValue, agentPid = 0;
        try
        {
            using (pipe)
            {
                if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out uint pid)) throw new Win32Exception();
                var path = ProcessPath(pid);
                who = $"pid {pid}";
                if (path is null || !string.Equals(Path.GetFullPath(path), Path.GetFullPath(appExe), StringComparison.OrdinalIgnoreCase))
                {
                    Log($"Conexão recusada de {path ?? "?"} (pid {pid})");
                    return;
                }
                agent = true;
                agentPid = pid;
                session = AgentRelauncher.SessionOf(pid);
                Log($"App conectado ({who}, sessão {session})");
                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 256, leaveOpen: true);
                using var writer = new StreamWriter(pipe, new UTF8Encoding(false), 256, leaveOpen: true) { AutoFlush = true, NewLine = "\n" };
                string? line;
                while ((line = reader.ReadLine()) is not null)
                {
                    var text = line.Trim();
                    var cmd = text.ToUpperInvariant();
                    string reply;
                    // "UPDATE <restorePoint 0|1> <reopen 0|1> <installer path>": silent install, see HelperUpdater
                    if (cmd.StartsWith("UPDATE "))
                    {
                        var parts = text.Split(' ', 4);
                        reply = parts.Length == 4
                            ? updater.Prepare(parts[3], parts[1] == "1", parts[2] == "1", session, agentPid)
                            : "ERR uso: UPDATE <ponto 0|1> <reabrir 0|1> <arquivo>";
                        if (reply.StartsWith("OK")) { bye = true; lock (gate) saidBye[pid] = DateTime.UtcNow; } // closing to update is not a crash
                        writer.WriteLine(reply);
                        continue;
                    }
                    switch (cmd)
                    {
                        case "ENABLE":
                            lock (gate)
                            {
                                owner = me;
                                // also when already on: the controller may have come back on another USB port, under a new id
                                if (!cloakOn) Configure("app pediu ocultação");
                                else if (PadsToHide(Win32.PresentDeviceIds("HID")).Any(p => { lock (hidden) return !hidden.Contains(p); })) Configure("controle novo");
                                SetCloak(true, $"app ativo ({who})");
                                reply = State();
                            }
                            break;
                        case "DISABLE":
                            lock (gate) { if (owner == me) owner = null; SetCloak(false, $"app pausou ({who})"); reply = State(); }
                            break;
                        case "STATUS":
                            lock (gate) reply = State();
                            break;
                        case "BYE": // intentional exit: do not reopen the agent when this or any later connection of the process closes
                            bye = true;
                            lock (gate) saidBye[pid] = DateTime.UtcNow;
                            reply = "OK bye";
                            break;
                        default:
                            reply = "ERR comando desconhecido";
                            break;
                    }
                    writer.WriteLine(reply);
                }
            }
        }
        catch (Exception ex) { Log($"Conexão {who} terminou com erro: {ex.Message}"); }
        finally
        {
            lock (gate)
            {
                if (owner == me) { owner = null; SetCloak(false, $"app fechou ({who})"); }
            }
            // A process that already said BYE on another connection is exiting on purpose, too.
            if (!bye && agent) lock (gate) { PruneBye(); bye = saidBye.ContainsKey(agentPid); }
            Log($"App desconectado ({who}{(bye ? ", saída normal" : "")})");
            if (agent && !bye && !cts.IsCancellationRequested && session != uint.MaxValue) relauncher.ConnectionLost(session, who);
        }
    }

    string State() => $"OK {(cloakOn ? "on" : "off")} {(HidHideCli.Find() is null ? "nohidhide" : "hidhide")} {lastError}".TrimEnd();

    static string? ProcessPath(uint pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern bool GetNamedPipeClientProcessId(Microsoft.Win32.SafeHandles.SafePipeHandle pipe, out uint pid);
    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
