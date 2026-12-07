using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Win32;

namespace GameSirMacros.App.Services;

/// <summary>
/// Per-user installer/uninstaller built into the app exe (no admin, no scripts):
/// GameSirMacros-Setup-x.y.z.exe is this same exe; started under a "Setup" name (or with
/// <c>--install</c>) it installs itself to %LOCALAPPDATA%\Programs\GameSir Macros, adds Start menu
/// (and optional desktop) shortcuts, an "Apps instalados" entry and optional start with Windows.
/// <c>--uninstall</c> reverses all of it; drivers stay (they belong to the setup wizard).
/// </summary>
public static class Installer
{
    public const string InstallArg = "--install", UninstallArg = "--uninstall";
    public const string ExitEventName = @"Local\GameSirMacros.v2.Exit";
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameSirMacros";
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string DisplayName = "GameSir Macros";
    const string ExeName = "GameSirMacros.exe";

    public static string InstallDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", DisplayName);
    public static string InstalledExe => Path.Combine(InstallDir, ExeName);
    static string StartMenuLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");
    static string DesktopLink => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DisplayName + ".lnk");
    static string Version => typeof(Installer).Assembly.GetName().Version?.ToString(3) ?? "0";

    public static bool IsSetupLaunch(string[] args) =>
        args.Contains(InstallArg) ||
        (Path.GetFileNameWithoutExtension(Environment.ProcessPath ?? "").Contains("setup", StringComparison.OrdinalIgnoreCase)
         && !args.Contains(UninstallArg));

    public static string? InstalledVersion
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(UninstallKey);
            return k?.GetValue("DisplayVersion") as string;
        }
    }

    public static bool AutostartEnabled
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue("GameSirMacros") is string; }
    }

    public sealed record Options(bool DesktopShortcut, bool StartWithWindows, bool LaunchAfter);

    public static void Install(Options o, Action<string> progress)
    {
        progress("Fechando o GameSir Macros, se estiver aberto…");
        CloseRunningInstances();

        progress("Copiando arquivos…");
        Directory.CreateDirectory(InstallDir);
        var tmp = InstalledExe + ".new";
        File.Copy(Environment.ProcessPath!, tmp, true);
        File.Move(tmp, InstalledExe, true);

        progress("Criando atalhos…");
        CreateShortcut(StartMenuLink, InstalledExe, "Macros nos botões traseiros do GameSir G7 Pro");
        if (o.DesktopShortcut) CreateShortcut(DesktopLink, InstalledExe, "GameSir Macros");
        else TryDelete(DesktopLink);

        progress("Registrando em Apps instalados…");
        using (var k = Registry.CurrentUser.CreateSubKey(UninstallKey))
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

    /// <summary>Runs from the installed exe. Returns false if the user refused to close the app.</summary>
    public static void Uninstall(bool deleteUserData, Action<string> progress)
    {
        progress("Fechando o GameSir Macros…");
        CloseRunningInstances();

        progress("Desligando a ocultação do controle…");
        // Prompt-free first; then one UAC prompt to remove the tasks and this app from HidHide.
        if (TaskExists(HidHideService.TaskOff))
        {
            RunHidden(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), $"/run /tn \"{HidHideService.TaskOff}\"", 5000);
            try
            {
                using var p = Process.Start(new ProcessStartInfo(Environment.ProcessPath!, $"{HidHideService.AdminArg} remove") { UseShellExecute = true, Verb = "runas" });
                p?.WaitForExit(60_000);
            }
            catch { /* UAC refused: tasks stay registered but cloaking is already off */ }
        }

        progress("Removendo atalhos e registro…");
        TryDelete(StartMenuLink);
        TryDelete(DesktopLink);
        using (var run = Registry.CurrentUser.OpenSubKey(RunKey, true)) run?.DeleteValue("GameSirMacros", false);
        Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false);

        if (deleteUserData)
        {
            progress("Apagando perfis e logs…");
            TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameSirMacros"));
            TryDeleteDir(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "GameSirMacros"));
        }

        progress("Removendo arquivos…");
        // The running exe can't delete itself: a hidden cmd removes the folder once we've exited.
        var dir = Path.GetDirectoryName(Environment.ProcessPath!)!;
        if (string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(InstallDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase))
        {
            Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"),
                $"/d /c ping 127.0.0.1 -n 4 >nul & rmdir /s /q \"{dir}\"")
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetTempPath() });
        }
        progress("Pronto");
    }

    /// <summary>Asks a running instance to exit cleanly (so it turns cloaking off) and waits.</summary>
    static void CloseRunningInstances()
    {
        var self = Environment.ProcessId;
        var others = Process.GetProcessesByName("GameSirMacros").Where(p => p.Id != self).ToList();
        if (others.Count == 0) return;
        try { using var ev = EventWaitHandle.OpenExisting(ExitEventName); ev.Set(); } catch { }
        foreach (var p in others)
        {
            try { if (!p.WaitForExit(8000)) { p.Kill(); p.WaitForExit(3000); } } catch { }
            p.Dispose();
        }
        Thread.Sleep(300);
    }

    static bool TaskExists(string name) => RunHidden(Path.Combine(Environment.SystemDirectory, "schtasks.exe"), $"/query /tn \"{name}\"", 4000) == 0;

    static int RunHidden(string exe, string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p is null) return -1;
            p.StandardOutput.ReadToEndAsync(); p.StandardError.ReadToEndAsync();
            return p.WaitForExit(timeoutMs) ? p.ExitCode : -2;
        }
        catch { return -3; }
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
