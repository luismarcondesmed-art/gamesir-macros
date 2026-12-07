using System;
using System.IO;
using System.Threading;
using GameSirMacros.Infrastructure.Ipc;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.Agent;

/// <summary>Moves users off 2.5.x: closes the old single-process app and removes the 2.5.0 per-user copy.</summary>
static class LegacyInstall
{
    const string DisplayName = "GameSir Macros";
    static string OldUserDir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", DisplayName);

    /// <summary>The old app owns the virtual pad and the keyboard hook: ask it to quit (it supports a quit event).</summary>
    public static void StopOldApp(ILogger log)
    {
        if (!Mutex.TryOpenExisting(AgentPipe.LegacyMutex, out var m)) return;
        m.Dispose();
        log.LogInformation("Versão anterior do GameSir Macros em execução: pedindo para fechar");
        if (EventWaitHandle.TryOpenExisting(AgentPipe.LegacyExitEvent, out var exit))
        {
            using (exit) exit.Set();
            for (int i = 0; i < 50 && Mutex.TryOpenExisting(AgentPipe.LegacyMutex, out var still); i++) { still.Dispose(); Thread.Sleep(100); }
        }
        if (Mutex.TryOpenExisting(AgentPipe.LegacyMutex, out var left)) { left.Dispose(); log.LogWarning("A versão anterior não fechou; feche-a pela bandeja"); }
    }

    /// <summary>Only from the MSI install in Program Files, never from a dev build.</summary>
    public static void RemoveOldUserInstall(ILogger log)
    {
        var here = AppContext.BaseDirectory.TrimEnd('\\');
        var pf = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), DisplayName);
        if (!string.Equals(here, pf, StringComparison.OrdinalIgnoreCase)) return;
        try
        {
            bool found = Directory.Exists(OldUserDir);
            if (found)
            {
                Directory.Delete(OldUserDir, true);
                log.LogInformation("Instalação antiga por usuário removida: {Dir}", OldUserDir);
            }
            using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameSirMacros"))
                if (k is not null) found = true;
            Registry.CurrentUser.DeleteSubKeyTree(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\GameSirMacros", false);
            var oldStart = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), DisplayName + ".lnk");
            if (File.Exists(oldStart)) File.Delete(oldStart);
            // 2.5.0 put its own desktop link on the user's desktop; the MSI puts one on the public desktop.
            var userDesk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), DisplayName + ".lnk");
            var publicDesk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory), DisplayName + ".lnk");
            if (found && File.Exists(userDesk) && File.Exists(publicDesk)) File.Delete(userDesk);
        }
        catch (Exception ex) { log.LogWarning(ex, "Não foi possível remover a instalação antiga em {Dir}", OldUserDir); }
    }
}
