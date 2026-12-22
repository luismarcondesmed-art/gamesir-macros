using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using GameSirMacros.Infrastructure.Update;

namespace GameSirMacros.Infrastructure.Helper;

/// <summary>
/// Silent update run by the Helper service (LocalSystem): no installer window and no permission prompt, then the app
/// reopens by itself. The agent hands over the installer it downloaded; the service trusts nothing about it:
/// <list type="number">
/// <item>it reads the official update.json itself (fixed https address, never one from the app);</item>
/// <item>it copies the file into a folder only SYSTEM and Administrators can write, and checks size and SHA-256 of
/// that copy against the manifest (checking the copy, not the original, so the file cannot be swapped after the
/// check);</item>
/// <item>it installs only a version newer than its own.</item>
/// </list>
/// The installer stops and replaces this very service; a marker file tells the new one to reopen the app.
/// </summary>
public sealed class HelperUpdater(AgentRelauncher relauncher, Action<string> log)
{
    static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "GameSirMacros", "update");
    static string Marker => Path.Combine(Dir, "reabrir.txt");
    static readonly TimeSpan MarkerMaxAge = TimeSpan.FromMinutes(15);
    int busy;

    static Version Current => typeof(HelperUpdater).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    /// <summary>Checks the file and starts the install in the background once the app has closed.
    /// Returns the pipe reply: "OK x.y.z" or "ERR reason".</summary>
    public string Prepare(string source, bool restorePoint, bool reopen, uint session, uint agentPid)
    {
        if (Interlocked.Exchange(ref busy, 1) == 1) return "ERR atualização já em andamento";
        bool started = false;
        try
        {
            if (!File.Exists(source)) return "ERR arquivo não encontrado";
            var m = FetchManifest();
            bool bundle = source.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);

            CreateProtectedDir();
            var latest = ParseVersion(m.Version);
            var dest = Path.Combine(Dir, bundle ? $"GameSirMacros-Setup-{latest}.exe" : $"GameSirMacros-{latest}.msi");
            File.Copy(source, dest, overwrite: true);
            long size = new FileInfo(dest).Length;
            string hash;
            using (var fs = File.OpenRead(dest)) hash = Convert.ToHexString(SHA256.HashData(fs));
            if (Refusal(m, bundle, Current, size, hash) is { } refusal)
            {
                try { File.Delete(dest); } catch { }
                log($"Atualização recusada: {refusal} ({size} bytes, SHA-256 {hash})");
                return "ERR " + refusal;
            }
            log($"Atualização {Current} → {latest} conferida ({size} bytes); instalando quando o app fechar");
            var t = new Thread(() => Install(dest, bundle, restorePoint, reopen, session, agentPid)) { IsBackground = true, Name = "HelperUpdate" }; // background: the installer stops this service and must not find it still running
            t.Start();
            started = true;
            return $"OK {latest}";
        }
        catch (Exception ex) { log("Atualização: falha ao preparar: " + ex.Message); return "ERR " + ex.Message; }
        finally { if (!started) Volatile.Write(ref busy, 0); }
    }

    /// <summary>Why the copied file must not be installed, or null when it is the official, newer version.</summary>
    internal static string? Refusal(UpdateManifest m, bool bundle, Version current, long size, string sha256)
    {
        if (ParseVersion(m.Version) is not { } latest) return "versão inválida no manifesto";
        if (latest <= current) return $"versão {latest} não é mais nova que {current}";
        var asset = bundle ? m.Bundle : m.Msi;
        if (asset is null || asset.Sha256?.Length != 64) return "manifesto sem o instalador";
        if (asset.Size > 0 && size != asset.Size || !sha256.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase)) return "arquivo não confere com o manifesto oficial";
        return null;
    }

    internal static Version? ParseVersion(string? text) => Version.TryParse(text, out var v) ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : null;

    /// <summary>The session to reopen the app in, or null for a stale or damaged marker.</summary>
    internal static uint? SessionToReopen(string marker, TimeSpan age) => age <= MarkerMaxAge && uint.TryParse(marker.Trim(), out var s) ? s : null;

    static UpdateManifest FetchManifest()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("GameSirMacros-Helper/" + Current.ToString(3));
        return http.GetFromJsonAsync<UpdateManifest>(UpdateService.DefaultFeed, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })
                   .GetAwaiter().GetResult() ?? throw new InvalidOperationException("manifesto vazio");
    }

    void Install(string file, bool bundle, bool restorePoint, bool reopen, uint session, uint agentPid)
    {
        try
        {
            // The app closes right after the "OK": wait for it so no file is in use (Windows would ask to close it).
            WaitExit(agentPid, TimeSpan.FromSeconds(30));
            WaitWindowsClosed(session, TimeSpan.FromSeconds(30));
            if (reopen) File.WriteAllText(Marker, session.ToString());
            var psi = bundle
                ? new ProcessStartInfo(file, "/quiet /norestart" + (restorePoint ? "" : " -disablesystemrestore"))
                : new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/i \"{file}\" /qn /norestart" + (restorePoint ? "" : " MSIFASTINSTALL=1"));
            psi.UseShellExecute = false;
            psi.WorkingDirectory = Dir;
            log($"Instalando sem janelas: {Path.GetFileName(file)} {psi.Arguments}");
            using var p = Process.Start(psi)!;
            p.WaitForExit();
            // Usually this service was stopped and replaced before getting here; when it was not (the install failed
            // early, or the service was not part of it) the app still has to come back.
            log($"Instalador terminou com código {p.ExitCode}");
            ReopenIfMarked("instalador terminou");
        }
        catch (Exception ex)
        {
            log("Atualização falhou: " + ex.Message);
            ReopenIfMarked("atualização falhou");
        }
        finally { Volatile.Write(ref busy, 0); }
    }

    /// <summary>Service start: a marker left by the previous service means an update just replaced it.</summary>
    public void ResumeAfterUpdate() => ThreadPool.QueueUserWorkItem(_ => ReopenIfMarked("serviço novo iniciado"));

    void ReopenIfMarked(string why)
    {
        try
        {
            if (!File.Exists(Marker)) return;
            var age = DateTime.UtcNow - File.GetLastWriteTimeUtc(Marker);
            var text = File.ReadAllText(Marker).Trim();
            File.Delete(Marker);
            if (SessionToReopen(text, age) is not { } session) { log("Marca de reabertura antiga ignorada"); return; }
            // the new service starts while Windows Installer is still finishing: let it end first
            var until = DateTime.UtcNow.AddMinutes(2);
            while (AgentRelauncher.InstallerRunning() && DateTime.UtcNow < until) Thread.Sleep(500);
            Thread.Sleep(1000);
            log($"Reabrindo o app depois da atualização ({why})");
            relauncher.LaunchNow(session, "--open --updated");
        }
        catch (Exception ex) { log("Falha ao reabrir o app depois da atualização: " + ex.Message); }
    }

    static void WaitExit(uint pid, TimeSpan max)
    {
        try { using var p = Process.GetProcessById((int)pid); p.WaitForExit(max); }
        catch (ArgumentException) { } // already gone
    }

    static void WaitWindowsClosed(uint session, TimeSpan max)
    {
        var until = DateTime.UtcNow + max;
        while (DateTime.UtcNow < until)
        {
            bool any = false;
            foreach (var p in Process.GetProcessesByName("GameSirMacros")) using (p) any |= (uint)p.SessionId == session;
            if (!any) return;
            Thread.Sleep(250);
        }
    }

    /// <summary>The copy is checked here, so nobody but SYSTEM and Administrators may write to the folder.</summary>
    static void CreateProtectedDir()
    {
        var sec = new DirectorySecurity();
        sec.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        foreach (var sid in new[] { WellKnownSidType.LocalSystemSid, WellKnownSidType.BuiltinAdministratorsSid })
            sec.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(sid, null), FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        // Always a fresh folder owned by SYSTEM: one that already exists could have been made by a user (its owner can
        // change the permissions back) or be a link to somewhere else. Deleting a link removes only the link.
        var di = new DirectoryInfo(Dir);
        if (di.Exists)
        {
            if (di.Attributes.HasFlag(FileAttributes.ReparsePoint)) di.Delete();
            else di.Delete(recursive: true);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Dir)!);
        new DirectoryInfo(Dir).Create(sec);
    }
}
