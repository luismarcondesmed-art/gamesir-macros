using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>Start-with-Windows (HKCU Run key).</summary>
public sealed class AutostartService(ILogger<AutostartService> log)
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "GameSirMacros";
    public const string MinimizedArg = "--minimized";

    public bool IsEnabled
    {
        get
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string v && v.Contains(Environment.ProcessPath ?? "\0", StringComparison.OrdinalIgnoreCase);
        }
    }

    /// <summary>Any GameSirMacros Run entry, even pointing at another copy of the exe.</summary>
    public bool HasEntry
    {
        get { using var k = Registry.CurrentUser.OpenSubKey(RunKey); return k?.GetValue(Name) is string; }
    }

    public void Set(bool enabled)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled) k.SetValue(Name, $"\"{Environment.ProcessPath}\" {MinimizedArg}");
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
