using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.App.Services;

/// <summary>
/// "Desinstalar" in the app: hands over to Windows Installer (same as Settings → Apps). The MSI
/// stops and removes the helper service, turns HidHide hiding off and, when asked, deletes the
/// user's profiles and logs. The drivers stay unless the user ticks their removal.
/// </summary>
public sealed class Uninstaller(MacroRuntime runtime, ILogger<Uninstaller> log)
{
    /// <summary>Same value as UpgradeCode in installer/Package.wxs.</summary>
    public const string UpgradeCode = "{7C3E2A51-4B8D-4F0E-9A61-2D5B8E4C1F37}";

    /// <summary>Same value as UpgradeCode in installer/bundle/Bundle.wxs.</summary>
    public const string BundleUpgradeCode = "{3F8A6D21-9C4B-4E7A-B1D5-7E2C9A0F4B68}";

    /// <summary>Uninstall command of the Setup.exe install (its cached copy), or null when the MSI was installed on its own.</summary>
    public static string? BundleUninstallCommand()
    {
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = hklm.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root is null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name);
                if (k?.GetValue("BundleUpgradeCode") is not string[] codes) continue;
                if (!codes.Any(c => c.Equals(BundleUpgradeCode, StringComparison.OrdinalIgnoreCase))) continue;
                if (k.GetValue("BundleCachePath") is string exe && File.Exists(exe)) return $"\"{exe}\" /uninstall";
                if (k.GetValue("UninstallString") is string cmd && cmd.Length > 0) return cmd;
            }
        }
        return null;
    }

    public sealed record DriverEntry(string Name, string Command);

    /// <summary>Product code of the installed MSI, or null (e.g. running a dev build).</summary>
    public static string? InstalledProductCode()
    {
        var sb = new StringBuilder(39);
        return MsiEnumRelatedProducts(UpgradeCode, 0, 0, sb) == 0 ? sb.ToString() : null;
    }

    /// <summary>ViGEmBus / HidHide uninstall commands from Apps &amp; Features.</summary>
    public static List<DriverEntry> Drivers()
    {
        var found = new List<DriverEntry>();
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            using var hklm = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var root = hklm.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
            if (root is null) continue;
            foreach (var name in root.GetSubKeyNames())
            {
                using var k = root.OpenSubKey(name);
                if (k?.GetValue("DisplayName") is not string dn) continue;
                if (!dn.Contains("ViGEm Bus", StringComparison.OrdinalIgnoreCase) && !dn.StartsWith("HidHide", StringComparison.OrdinalIgnoreCase)) continue;
                if (k.GetValue("SystemComponent") is int sys && sys == 1) continue;
                if ((k.GetValue("UninstallString") as string) is not { Length: > 0 } cmd) continue;
                if (found.Any(f => f.Name == dn)) continue;
                found.Add(new DriverEntry(dn, cmd));
            }
        }
        return found;
    }

    /// <summary>Runs the chosen steps; returns false when there is no MSI install to remove.</summary>
    public bool Start(bool deleteUserData, bool removeDrivers)
    {
        var code = InstalledProductCode();
        if (code is null) { log.LogWarning("Desinstalar: nenhuma instalação MSI encontrada"); return false; }
        log.LogInformation("Desinstalar: produto {Code}, apagar dados {Data}, remover drivers {Drivers}", code, deleteUserData, removeDrivers);

        if (removeDrivers)
            foreach (var d in Drivers())
            {
                try
                {
                    log.LogInformation("Removendo driver {Name}: {Cmd}", d.Name, d.Command);
                    var (exe, args) = Split(d.Command);
                    if (Path.GetFileName(exe).Equals("MsiExec.exe", StringComparison.OrdinalIgnoreCase)) args = args.Replace("/I", "/X", StringComparison.OrdinalIgnoreCase);
                    using var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true });
                    p?.WaitForExit();
                    log.LogInformation("Driver {Name}: código {Code}", d.Name, p?.ExitCode);
                }
                catch (Win32Exception ex) when (ex.NativeErrorCode == 1223) { log.LogInformation("Remoção de {Name} cancelada", d.Name); }
                catch (Exception ex) { log.LogError(ex, "Falha ao remover {Name}", d.Name); }
            }

        // Stop the agent first: it un-hides the controller and frees its files.
        runtime.ExitAgent();
        var data = deleteUserData ? " REMOVEUSERDATA=1" : "";
        if (BundleUninstallCommand() is { } bundle)
        {
            // Installed with Setup.exe: remove through it so its own entry in Settings, Apps goes too.
            var (exe, args) = Split(bundle);
            Process.Start(new ProcessStartInfo(exe, args + data) { UseShellExecute = true });
            log.LogInformation("Desinstalador do Setup iniciado: {Exe} {Args}", exe, args + data);
            return true;
        }
        var msiArgs = $"/x {code}" + data;
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), msiArgs) { UseShellExecute = true });
        log.LogInformation("Windows Installer iniciado: msiexec {Args}", msiArgs);
        return true;
    }

    static (string Exe, string Args) Split(string cmd)
    {
        cmd = cmd.Trim();
        if (cmd.StartsWith('"')) { int q = cmd.IndexOf('"', 1); return (cmd[1..q], cmd[(q + 1)..].Trim()); }
        int exeEnd = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exeEnd < 0 ? (cmd, "") : (cmd[..(exeEnd + 4)], cmd[(exeEnd + 4)..].Trim());
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)]
    static extern uint MsiEnumRelatedProducts(string upgradeCode, uint reserved, uint index, StringBuilder productCode);
}
