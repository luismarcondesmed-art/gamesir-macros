using System.Diagnostics;
using System.Security.Principal;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Drivers;

/// <summary>
/// Optional: hides the physical GameSir gamepad from games (so they only see the virtual pad and
/// never get double input), while this app stays allowed to read it. Only the XInput gamepad
/// collection (IG_) is hidden — never the keyboard interface Nexus uses for the back buttons.
///
/// Hiding is tied to the app being active: the device list is configured once (one UAC prompt),
/// and the global HidHide "cloak" switch is flipped on while the app runs with macros enabled and
/// off on exit, crash, logoff or when macros are paused. Flipping the switch needs admin rights, so
/// the one-time setup registers two on-demand scheduled tasks (highest privileges, current user
/// only, run/read rights only) that run HidHideCLI from Program Files through a headless console.
/// </summary>
public sealed class HidHideService(DriverManager drivers, ILogger<HidHideService> log)
{
    public const string GameSirVid = "VID_3537";
    public const string TaskFolder = @"\GameSirMacros\";
    public const string TaskOn = TaskFolder + "HidHideCloakOn";
    public const string TaskOff = TaskFolder + "HidHideCloakOff";
    public const string AdminArg = "--hidhide-admin";

    public string? CliPath
    {
        get
        {
            var roots = new[] { Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) };
            foreach (var r in roots)
            {
                var dir = Path.Combine(r, "Nefarius Software Solutions");
                if (!Directory.Exists(dir)) continue;
                var hit = Directory.EnumerateFiles(dir, "HidHideCLI.exe", SearchOption.AllDirectories)
                    .OrderByDescending(f => f.Contains(@"\x64\", StringComparison.OrdinalIgnoreCase)).FirstOrDefault();
                if (hit is not null) return hit;
            }
            return null;
        }
    }

    /// <summary>Quiet variant for the live status panel.</summary>
    public int CountGamepads() => Win32.PresentDeviceIds("HID").Count(id => id.Contains(GameSirVid, StringComparison.OrdinalIgnoreCase) && id.Contains("IG_", StringComparison.OrdinalIgnoreCase));

    /// <summary>Device instance paths of the GameSir gamepad HID collections currently present.</summary>
    public List<string> FindGamepadInstances()
    {
        var all = Win32.PresentDeviceIds("HID");
        var pads = all.Where(id => id.Contains(GameSirVid, StringComparison.OrdinalIgnoreCase) && id.Contains("IG_", StringComparison.OrdinalIgnoreCase)).ToList();
        log.LogInformation("HID presentes: {All}; GameSir (gamepad): {Pads}", all.Count, pads.Count == 0 ? "nenhum" : string.Join(" | ", pads));
        return pads;
    }

    /// <summary>
    /// One UAC prompt: registers this app, hides the GameSir gamepad, turns cloaking on and installs
    /// the tasks that later switch cloaking without prompts.
    /// </summary>
    public async Task<bool> HideAsync(CancellationToken ct)
    {
        _ = CliPath ?? throw new DriverInstallException("HidHide não está instalado.");
        var pads = FindGamepadInstances();
        if (pads.Count == 0) throw new DriverInstallException("Controle GameSir não encontrado. Conecte pelo cabo ou dongle.");
        var sid = WindowsIdentity.GetCurrent().User?.Value ?? throw new DriverInstallException("Usuário do Windows não identificado.");
        var args = $"{AdminArg} hide {sid} " + string.Join(" ", pads.Select(Quote));
        log.LogInformation("Ocultando controle físico dos jogos via HidHide (com ocultação automática)");
        var code = await drivers.RunElevatedAsync(Environment.ProcessPath!, args, ct).ConfigureAwait(false);
        if (code != 0) log.LogWarning("Configuração do HidHide terminou com código {Code} ({Meaning})", code, HidHideAdmin.Describe(code));
        return code == 0;
    }

    public async Task<bool> UnhideAsync(CancellationToken ct)
    {
        _ = CliPath ?? throw new DriverInstallException("HidHide não está instalado.");
        var pads = FindGamepadInstances();
        var args = $"{AdminArg} show " + string.Join(" ", pads.Select(Quote));
        log.LogInformation("Mostrando controle físico novamente via HidHide");
        var code = await drivers.RunElevatedAsync(Environment.ProcessPath!, args.TrimEnd(), ct).ConfigureAwait(false);
        return code == 0;
    }

    /// <summary>True when the prompt-free cloak tasks are registered.</summary>
    public bool CloakTasksInstalled => RunSchtasks($"/query /tn \"{TaskOff}\"", 3000) == 0 && RunSchtasks($"/query /tn \"{TaskOn}\"", 3000) == 0;

    /// <summary>
    /// Switches HidHide cloaking without a prompt (through the scheduled task). Synchronous and
    /// bounded, so it is safe from exit/crash paths. Returns false when the tasks are missing.
    /// </summary>
    public bool SetCloak(bool on, string reason)
    {
        var sw = Stopwatch.StartNew();
        int code = RunSchtasks($"/run /tn \"{(on ? TaskOn : TaskOff)}\"", 4000);
        if (code == 0) log.LogInformation("HidHide: ocultação {State} ({Reason}, {Ms} ms)", on ? "LIGADA" : "DESLIGADA", reason, sw.ElapsedMilliseconds);
        else log.LogWarning("HidHide: não foi possível {Action} a ocultação ({Reason}); tarefa ausente ou bloqueada (código {Code})", on ? "ligar" : "desligar", reason, code);
        return code == 0;
    }

    /// <summary>Fallback when the tasks are missing: turns cloaking off with a UAC prompt.</summary>
    public async Task<bool> CloakOffElevatedAsync(CancellationToken ct)
    {
        var code = await drivers.RunElevatedAsync(Environment.ProcessPath!, $"{AdminArg} cloak-off", ct).ConfigureAwait(false);
        return code == 0;
    }

    static string Quote(string s) => "\"" + s.Replace("\"", "") + "\"";

    static int RunSchtasks(string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p is null) return -1;
            p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -2; }
            return p.ExitCode;
        }
        catch { return -3; }
    }
}
