using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.ServiceProcess;
using System.Threading;
using GameSirMacros.Infrastructure.Helper;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Win32;

namespace GameSirMacros.App.Services;

/// <summary>
/// Installer/uninstaller built into the app exe (no scripts). GameSirMacros-Setup-x.y.z.exe is this
/// same exe; under a "Setup" name (or with <c>--install</c>) it shows the wizard.
/// One UAC prompt installs the system part: the exe in Program Files (protected, because the
/// LocalSystem helper service runs it), the "GameSir Macros Helper" service that owns HidHide,
/// the Start menu shortcut and the Apps entry. The per-user part (desktop shortcut, start with
/// Windows, launching the app) runs unelevated. Drivers stay (they belong to the setup wizard).
/// </summary>
public static class Installer
{
    public const string InstallArg = "--install", UninstallArg = "--uninstall";
    public const string InstallSystemArg = "--install-system", UninstallSystemArg = "--uninstall-system";
    public const string ExitEventName = @"Local\GameSirMacros.v2.Exit";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameSirMacros";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string DisplayName = "GameSir Macros";
    const string ExeName = "GameSirMacros.exe";
    const int OkCode = 0, Cancelled = 1223;

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DisplayName);
    public static string InstalledExe => Path.Combine(InstallDir, ExeName);
    static string CommonStartLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonPrograms), DisplayName + ".lnk");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DisplayName + ".lnk");
    // v2.5.0 installed per user without admin; migrated away on install.
    static string OldUserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", DisplayName);
    static string OldUserStartLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");
    static string Version => typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "0";
    static string LogFile => Path.Combine(Path.GetTempPath(), "GameSirMacros-setup.log");

    public static bool IsSetupLaunch(string[] args) =>
        args.Contains(InstallArg) ||
        (Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").Contains("setup", StringComparison.OrdinalIgnoreCase)
         && !args.Contains(UninstallArg));

    public static string? InstalledVersion
    {
        get
        {
            using var k = Registry.LocalMachine.OpenSubKey(UninstallKey);
            return k?.GetValue("DisplayVersion") as string;
        }
    }

    public static bool AutostartEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("GameSirMacros") is string; }
    }

    public sealed record Options(bool DesktopShortcut, bool StartWithWindows, bool LaunchAfter);

    // ======================= unelevated (wizard) =======================

    public static void Install(Options o, Action<string> progress)
    {
        progress("Confirme a permissão do Windows…");
        RunElevated(Environment.ProcessPath!, $"{InstallSystemArg} {Environment.ProcessId}", "instalar");

        progress("Ajustes do seu usuário…");
        // Migrate the v2.5.0 per-user install.
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);
        TryDelete(OldUserStartLink);
        TryDeleteDir(OldUserDir);

        if (o.DesktopShortcut) CreateShortcut(DesktopLink, InstalledExe, "GameSir Macros");
        else TryDelete(DesktopLink);
        using (var run = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (o.StartWithWindows) run.SetValue("GameSirMacros", $"\"{InstalledExe}\" {AutostartService.MinimizedArg}");
            else run.DeleteValue("GameSirMacros", false);
        }

        if (o.LaunchAfter)
        {
            progress("Abrindo…");
            Process.Start(new ProcessStartInfo(InstalledExe) { UseShellExecute = true, WorkingDirectory = InstallDir });
        }
        progress("Pronto");
    }

    public static void Uninstall(bool deleteUserData, Action<string> progress)
    {
        progress("Confirme a permissão do Windows…");
        RunElevated(Environment.ProcessPath!, $"{UninstallSystemArg} {Environment.ProcessId}", "desinstalar");

        progress("Removendo ajustes do seu usuário…");
        TryDelete(DesktopLink);
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true)) run?.DeleteValue("GameSirMacros", false);
        if (deleteUserData)
        {
            progress("Apagando perfis e logs…");
            TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameSirMacros"));
            TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros"));
        }
        progress("Pronto");
    }

    static void RunElevated(string exe, string args, string what)
    {
        Process? p;
        try { p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" }); }
        catch (Win32Exception ex) when (ex.NativeErrorCode == Cancelled)
        {
            throw new InvalidOperationException($"É preciso permitir no aviso do Windows para {what}.");
        }
        if (p is null) throw new InvalidOperationException("Não foi possível iniciar a etapa de administrador.");
        using (p)
        {
            p.WaitForExit();
            if (p.ExitCode != OkCode) throw new InvalidOperationException($"A etapa de administrador falhou (código {p.ExitCode}). Detalhes em {LogFile}.");
        }
    }

    // ======================= elevated (no UI) =======================

    public static int InstallSystem(int wizardPid)
    {
        try
        {
            Log($"==== Instalação {Version} ====");
            CloseRunningInstances(wizardPid);
            StopService();

            Directory.CreateDirectory(InstallDir);
            var tmp = InstalledExe + ".new";
            File.Copy(Environment.ProcessPath!, tmp, true);
            File.Move(tmp, InstalledExe, true);
            Log("Arquivo copiado para " + InstalledExe);

            var bin = $"\\\"{InstalledExe}\\\" {HelperService.ServiceArg}";
            if (ServiceExists()) Sc($"config {HelperService.Name} binPath= \"{bin}\" start= auto");
            else if (Sc($"create {HelperService.Name} binPath= \"{bin}\" start= auto DisplayName= \"{HelperService.DisplayNameText}\"") != 0)
                throw new InvalidOperationException("não foi possível criar o serviço");
            Sc($"description {HelperService.Name} \"Liga e desliga a ocultação do controle GameSir (HidHide) enquanto o GameSir Macros está ativo.\"");
            Sc($"failure {HelperService.Name} reset= 86400 actions= restart/5000/restart/5000/none/0");

            // Leftovers from 2.5.0 (scheduled tasks) are replaced by the service.
            Schtasks(@"/delete /tn ""\GameSirMacros\HidHideCloakOn"" /f");
            Schtasks(@"/delete /tn ""\GameSirMacros\HidHideCloakOff"" /f");

            // Starting the service turns any stuck cloak off and whitelists the installed exe.
            StartService();

            CreateShortcut(CommonStartLink, InstalledExe, "Macros nos botões traseiros do GameSir G7 Pro");
            using (var k = Registry.LocalMachine.CreateSubKey(UninstallKey))
            {
                k.SetValue("DisplayName", DisplayName);
                k.SetValue("DisplayVersion", Version);
                k.SetValue("Publisher", "GameSir Macros");
                k.SetValue("DisplayIcon", $"\"{InstalledExe}\",0");
                k.SetValue("InstallLocation", InstallDir);
                k.SetValue("UninstallString", $"\"{InstalledExe}\" {UninstallArg}");
                k.SetValue("InstallDate", DateTime.Now.ToString("yyyyMMdd"));
                k.SetValue("EstimatedSize", (int)(new FileInfo(InstalledExe).Length / 1024), RegistryValueKind.DWord);
                k.SetValue("NoModify", 1, RegistryValueKind.DWord);
                k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            }
            Log("Instalação concluída");
            return OkCode;
        }
        catch (Exception ex) { Log("ERRO: " + ex); return 2; }
    }

    public static int UninstallSystem(int wizardPid)
    {
        try
        {
            Log($"==== Desinstalação {Version} ====");
            CloseRunningInstances(wizardPid);
            StopService(); // the service turns hiding off when it stops
            Sc($"delete {HelperService.Name}");
            var cli = HidHideCli.Find();
            if (cli is not null)
            {
                Log("HidHide " + HidHideCli.Run(cli, "--cloak-off"));
                Log("HidHide " + HidHideCli.Run(cli, $"--app-unreg \"{InstalledExe}\""));
            }
            Schtasks(@"/delete /tn ""\GameSirMacros\HidHideCloakOn"" /f");
            Schtasks(@"/delete /tn ""\GameSirMacros\HidHideCloakOff"" /f");
            TryDelete(CommonStartLink);
            Registry.LocalMachine.DeleteSubKeyTree(UninstallKey, false);

            // Files: the exe is running (here and in the wizard); remove the folder once both exit.
            var dir = InstallDir;
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /q /c for /l %i in (1,1,120) do @(rmdir /s /q \"{dir}\" 2>nul & if exist \"{dir}\" ping -n 2 127.0.0.1 >nul)")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
            Log("Desinstalação concluída");
            return OkCode;
        }
        catch (Exception ex) { Log("ERRO: " + ex); return 2; }
    }

    static bool ServiceExists()
    {
        try { using var sc = new ServiceController(HelperService.Name); _ = sc.Status; return true; } catch { return false; }
    }

    static void StopService()
    {
        try
        {
            using var sc = new ServiceController(HelperService.Name);
            if (sc.Status != ServiceControllerStatus.Stopped) { sc.Stop(); sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(20)); }
            Log("Serviço parado");
        }
        catch (Exception ex) { Log("Parar serviço: " + ex.Message); }
    }

    static void StartService()
    {
        using var sc = new ServiceController(HelperService.Name);
        sc.Start();
        sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(20));
        Log("Serviço em execução");
    }

    /// <summary>Asks running instances to exit cleanly and waits.</summary>
    static void CloseRunningInstances(int wizardPid)
    {
        var self = Environment.ProcessId;
        var others = Process.GetProcessesByName("GameSirMacros").Where(p => p.Id != self && p.Id != wizardPid && !IsService(p)).ToList();
        if (others.Count == 0) return;
        try { using var ev = EventWaitHandle.OpenExisting(ExitEventName); ev.Set(); } catch { }
        foreach (var p in others)
        {
            try { if (!p.WaitForExit(8000)) { p.Kill(); p.WaitForExit(3000); } } catch { }
            p.Dispose();
        }
        Thread.Sleep(300);
        Log($"{others.Count} instância(s) fechada(s)");
    }

    static bool IsService(Process p) { try { return p.SessionId == 0; } catch { return false; } }

    static int Sc(string args) => RunHidden(Path.Combine(Environment.SystemDirectory, "sc.exe"), args);
    static int Schtasks(string args) => RunHidden(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), args);

    static int RunHidden(string exe, string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
            var err = p.StandardError.ReadToEndAsync();
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(30_000);
            Log($"{Path.GetFileName(exe)} {args} → {p.ExitCode} {(output + err.Result).Trim().Replace(Environment.NewLine, " | ")}");
            return p.ExitCode;
        }
        catch (Exception ex) { Log($"{exe} {args} → {ex.Message}"); return -1; }
    }

    static void Log(string line)
    {
        try { File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {line}{Environment.NewLine}"); } catch { }
    }

    static void CreateShortcut(string link, string target, string description)
    {
        var type = Type.GetTypeFromProgID("WScript.Shell") ?? throw new InvalidOperationException("WScript.Shell indisponível");
        dynamic shell = Activator.CreateInstance(type)!;
        try
        {
            dynamic sc = shell.CreateShortcut(link);
            sc.TargetPath = target;
            sc.WorkingDirectory = Path.GetDirectoryName(target);
            sc.IconLocation = target + ",0";
            sc.Description = description;
            sc.Save();
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject(sc);
        }
        finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(shell); }
    }

    static void TryDelete(string file) { try { if (File.Exists(file)) File.Delete(file); } catch { } }
    static void TryDeleteDir(string dir) { try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { } }
}
