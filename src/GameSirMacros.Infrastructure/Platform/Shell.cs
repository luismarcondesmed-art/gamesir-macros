using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>
/// "Start with Windows": HKCU Run value that starts the light background agent at sign-in.
/// The MSI creates it on install and removes it on uninstall; the app toggles it.
/// </summary>
public sealed class AutostartService(ILogger<AutostartService> log)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "GameSirMacros";

    /// <summary>The background agent next to this exe.</summary>
    public static string Target => Path.Combine(AppContext.BaseDirectory, GameSirMacros.Infrastructure.Ipc.AgentPipe.AgentExe);

    public bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string v && v.Contains(Target, StringComparison.OrdinalIgnoreCase);
        }
    }

    public void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(Name, $"\"{Target}\"");
        else k.DeleteValue(Name, false);
        log.LogInformation("Iniciar com o Windows: {State}", enabled ? "ligado" : "desligado");
    }
}

public sealed class ShellService(ILogger<ShellService> log)
{
    const string NexusAumid = @"GuangzhouChickenRunNetwor.16460D2A87234_0zmrycy25r4k8!App";

    public void OpenNexus()
    {
        log.LogInformation("Abrindo GameSir Nexus");
        try { Process.Start(new ProcessStartInfo("explorer.exe", @"shell:AppsFolder\" + NexusAumid) { UseShellExecute = true }); }
        catch (Exception ex) { log.LogError(ex, "Falha ao abrir o Nexus"); }
    }

    /// <summary>Opens a page of the Windows Settings app, e.g. "notifications" (ms-settings:notifications).</summary>
    public void OpenWindowsSettings(string page)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:" + page) { UseShellExecute = true }); }
        catch (Exception ex) { log.LogError(ex, "Falha ao abrir as Configurações do Windows ({Page})", page); }
    }

    public void OpenFolder(string path)
    {
        log.LogInformation("Abrindo pasta {Path}", path);
        Directory.CreateDirectory(path);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = true });
    }

    public void Select(string file)
    {
        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file}\"") { UseShellExecute = true });
    }
}
