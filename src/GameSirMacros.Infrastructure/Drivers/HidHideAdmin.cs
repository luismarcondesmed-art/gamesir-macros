using System.Diagnostics;
using System.Security;
using System.Text;

namespace GameSirMacros.Infrastructure.Drivers;

/// <summary>
/// The few operations that need administrator rights, run by this same exe started elevated
/// (one UAC prompt) with <c>--hidhide-admin &lt;op&gt; …</c>. Never runs anything but HidHideCLI and
/// schtasks. Writes its own small log because the main log file is held by the running app.
/// </summary>
public static class HidHideAdmin
{
    public const int Ok = 0, BadArgs = 2, CliMissing = 10, CliFailed = 11, TaskFailed = 12;

    public static string Describe(int code) => code switch
    {
        Ok => "ok",
        BadArgs => "argumentos inválidos",
        CliMissing => "HidHideCLI não encontrado",
        CliFailed => "HidHideCLI falhou",
        TaskFailed => "não foi possível registrar as tarefas de ocultação automática",
        1223 => "permissão recusada",
        _ => "código " + code,
    };

    static readonly string LogFile = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros", "logs", "admin.log");

    static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LogFile)!);
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}");
        }
        catch { }
    }

    /// <param name="args">Arguments after <c>--hidhide-admin</c>.</param>
    public static int Run(string[] args)
    {
        Log("Admin: " + string.Join(" ", args));
        try
        {
            if (args.Length == 0) return BadArgs;
            var op = args[0];
            if (op == "remove") return Remove();
            var cli = FindCli();
            if (cli is null) { Log("HidHideCLI não encontrado"); return CliMissing; }
            var self = Environment.ProcessPath!;
            switch (op)
            {
                case "hide":
                {
                    if (args.Length < 3 || !args[1].StartsWith("S-1-", StringComparison.Ordinal)) return BadArgs;
                    var sid = args[1];
                    var pads = args.Skip(2).ToList();
                    var cliArgs = $"--app-reg \"{self}\" " + string.Join(" ", pads.Select(p => $"--dev-hide \"{p}\"")) + " --cloak-on";
                    if (Cli(cli, cliArgs) != 0) return CliFailed;
                    return InstallTasks(cli, sid) ? Ok : TaskFailed;
                }
                case "show":
                {
                    var cliArgs = string.Join(" ", args.Skip(1).Select(p => $"--dev-unhide \"{p}\"")) + " --cloak-off";
                    return Cli(cli, cliArgs.Trim()) == 0 ? Ok : CliFailed;
                }
                case "cloak-off":
                    return Cli(cli, "--cloak-off") == 0 ? Ok : CliFailed;
                default:
                    return BadArgs;
            }
        }
        catch (Exception ex) { Log("Erro: " + ex); return CliFailed; }
    }

    /// <summary>Uninstall: cloak off, unregister this app, delete the tasks.</summary>
    static int Remove()
    {
        var cli = FindCli();
        if (cli is not null)
        {
            Cli(cli, "--cloak-off");
            Cli(cli, $"--app-unreg \"{Environment.ProcessPath}\"");
        }
        Schtasks($"/delete /tn \"{HidHideService.TaskOn}\" /f");
        Schtasks($"/delete /tn \"{HidHideService.TaskOff}\" /f");
        return Ok;
    }

    static string? FindCli()
    {
        foreach (var r in new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) })
        {
            var dir = Path.Combine(r, "Nefarius Software Solutions");
            if (!Directory.Exists(dir)) continue;
            var hit = Directory.EnumerateFiles(dir, "HidHideCLI.exe", SearchOption.AllDirectories)
                .OrderByDescending(f => f.Contains(@"\x64\", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
            if (hit is not null) return hit;
        }
        return null;
    }

    static bool InstallTasks(string cli, string sid)
    {
        bool ok = true;
        foreach (var (name, arg, what) in new[] { (HidHideService.TaskOn, "--cloak-on", "liga"), (HidHideService.TaskOff, "--cloak-off", "desliga") })
        {
            var xml = TaskXml(cli, arg, sid, $"GameSir Macros: {what} a ocultação do controle físico (HidHide). Executada pelo app, sem aviso do Windows.");
            var file = Path.Combine(Path.GetTempPath(), $"gsm-task-{Guid.NewGuid():N}.xml");
            try
            {
                File.WriteAllText(file, xml, Encoding.Unicode);
                ok &= Schtasks($"/create /tn \"{name}\" /xml \"{file}\" /f") == 0;
            }
            finally { try { File.Delete(file); } catch { } }
        }
        return ok;
    }

    /// <summary>
    /// On-demand task (no triggers), current user only, highest privileges. The security descriptor
    /// lets that user only read and run it (not change it), so it can't be repurposed. The command
    /// is the system's conhost in headless mode running HidHideCLI from Program Files: no window
    /// flashes and nothing user-writable is ever elevated.
    /// </summary>
    public static string TaskXml(string cli, string cliArg, string sid, string description)
    {
        string E(string s) => SecurityElement.Escape(s)!;
        var conhost = Path.Combine(Environment.SystemDirectory, "conhost.exe");
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <RegistrationInfo>
                <Description>{E(description)}</Description>
                <SecurityDescriptor>D:(A;;FA;;;BA)(A;;FA;;;SY)(A;;GRGX;;;{E(sid)})</SecurityDescriptor>
              </RegistrationInfo>
              <Principals>
                <Principal id="Author">
                  <UserId>{E(sid)}</UserId>
                  <LogonType>InteractiveToken</LogonType>
                  <RunLevel>HighestAvailable</RunLevel>
                </Principal>
              </Principals>
              <Settings>
                <MultipleInstancesPolicy>Queue</MultipleInstancesPolicy>
                <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
                <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
                <AllowStartOnDemand>true</AllowStartOnDemand>
                <ExecutionTimeLimit>PT1M</ExecutionTimeLimit>
                <Hidden>true</Hidden>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{E(conhost)}</Command>
                  <Arguments>--headless "{E(cli)}" {E(cliArg)}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }

    static int Cli(string cli, string args)
    {
        Log($"HidHideCLI {args}");
        int code = RunHidden(cli, args, out var output);
        Log($"  → {code} {output.Trim()}");
        return code;
    }

    static int Schtasks(string args)
    {
        int code = RunHidden(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args, out var output);
        Log($"schtasks {args} → {code} {output.Trim()}");
        return code;
    }

    static int RunHidden(string exe, string args, out string output)
    {
        using var p = Process.Start(new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        })!;
        var err = p.StandardError.ReadToEndAsync();
        output = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(30_000)) { try { p.Kill(); } catch { } output += " (tempo esgotado)"; return -1; }
        output += err.Result;
        return p.ExitCode;
    }
}
