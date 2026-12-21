using System.Diagnostics;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Update;

public sealed record UpdateAsset(string Url, string Sha256, long Size);

/// <summary>update.json published next to each release (public releases-only repository).</summary>
public sealed record UpdateManifest(string Version, string? MinVersion, string? Notes, string? Published, UpdateAsset Msi, UpdateAsset? Bundle);

public sealed record UpdateInfo(Version Version, UpdateManifest Manifest)
{
    /// <summary>The Setup.exe when published (keeps a single entry in Settings, Apps), else the MSI.</summary>
    public UpdateAsset Asset => Manifest.Bundle is { Url.Length: > 0, Sha256.Length: 64 } b ? b : Manifest.Msi;
    public bool IsBundle => ReferenceEquals(Asset, Manifest.Bundle);
}

/// <summary>
/// Checks the release feed, downloads the new Setup.exe (or MSI), verifies size and SHA-256, and hands it to
/// Windows Installer. Nothing is installed without the user confirming in the app.
/// </summary>
public sealed class UpdateService(ILogger<UpdateService> log)
{
    public const string DefaultFeed = "https://github.com/luismarcondesmed-art/gamesir-macros/releases/latest/download/update.json";

    static readonly HttpClient http = CreateHttp();

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("GameSirMacros/" + Current.ToString(3));
        return h;
    }

    public static Version Current => typeof(UpdateService).Assembly.GetName().Version is { } v ? new Version(v.Major, v.Minor, Math.Max(0, v.Build)) : new Version(0, 0, 0);

    static string DownloadFolder => Path.Combine(Path.GetTempPath(), "GameSirMacros", "update");

    /// <summary>The newer version, or null when this one is current. Throws when the feed can't be read.</summary>
    public async Task<UpdateInfo?> CheckAsync(string? feedUrl, CancellationToken ct)
    {
        var url = string.IsNullOrWhiteSpace(feedUrl) ? DefaultFeed : feedUrl.Trim();
        RequireHttps(url);
        log.LogInformation("Verificando atualizações em {Url}", url);
        var m = await http.GetFromJsonAsync<UpdateManifest>(url, new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true }, ct).ConfigureAwait(false)
                ?? throw new InvalidOperationException("Manifesto vazio");
        if (!Version.TryParse(m.Version, out var latest)) throw new InvalidOperationException($"Versão inválida no manifesto: {m.Version}");
        if (m.Msi is null || string.IsNullOrWhiteSpace(m.Msi.Url) || m.Msi.Sha256?.Length != 64) throw new InvalidOperationException("Manifesto sem MSI ou SHA-256");
        RequireHttps(m.Msi.Url);
        if (m.Bundle is { Url.Length: > 0 }) RequireHttps(m.Bundle.Url);
        latest = new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build));
        log.LogInformation("Versão publicada: {Latest} (esta: {Current})", latest, Current);
        return latest > Current ? new UpdateInfo(latest, m) : null;
    }

    /// <summary>Downloads the installer and checks it against the manifest; returns its path.</summary>
    public async Task<string> DownloadAsync(UpdateInfo u, IProgress<double>? progress, CancellationToken ct)
    {
        Directory.CreateDirectory(DownloadFolder);
        foreach (var old in Directory.EnumerateFiles(DownloadFolder)) { try { File.Delete(old); } catch { } }
        var asset = u.Asset;
        var path = Path.Combine(DownloadFolder, u.IsBundle ? $"GameSirMacros-Setup-{u.Version.ToString(3)}.exe" : $"GameSirMacros-{u.Version.ToString(3)}.msi");
        log.LogInformation("Baixando {Url}", asset.Url);
        using (var resp = await http.GetAsync(asset.Url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? asset.Size;
            await using var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
            await using var dst = File.Create(path);
            var buf = new byte[81920];
            long done = 0; int n;
            while ((n = await src.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                done += n;
                if (total > 0) progress?.Report(Math.Min(1, done / (double)total));
            }
        }
        var size = new FileInfo(path).Length;
        string hash;
        await using (var f = File.OpenRead(path)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct).ConfigureAwait(false));
        if ((asset.Size > 0 && size != asset.Size) || !hash.Equals(asset.Sha256, StringComparison.OrdinalIgnoreCase))
        {
            try { File.Delete(path); } catch { }
            log.LogError("Atualização rejeitada: SHA-256 {Hash} / {Size} bytes não confere com o manifesto ({Expected} / {ExpectedSize})", hash, size, asset.Sha256, asset.Size);
            throw new InvalidOperationException("O arquivo baixado não confere com a assinatura SHA-256 publicada. Nada foi instalado.");
        }
        log.LogInformation("Atualização baixada e conferida: {Path} ({Size} bytes, SHA-256 {Hash})", path, size, hash);
        return path;
    }

    /// <summary>Opens the downloaded Setup.exe or MSI (Windows asks for permission; its last page reopens the app).</summary>
    public void StartInstall(string path, bool restorePoint = false)
    {
        log.LogInformation("Iniciando instalação da atualização: {Path} (ponto de restauração: {On})", path, restorePoint);
        var psi = path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/i \"{path}\"{MsiFast(restorePoint)}")
            : new ProcessStartInfo(path, BundleFast(restorePoint));
        psi.UseShellExecute = true;
        Process.Start(psi);
    }

    /// <summary>Installs without the wizard (only the Windows permission prompt): used when the user quits the app.</summary>
    public void StartSilentInstall(string path, bool restorePoint = false)
    {
        log.LogInformation("Instalando a atualização sem janelas ao sair: {Path} (ponto de restauração: {On})", path, restorePoint);
        var psi = path.EndsWith(".msi", StringComparison.OrdinalIgnoreCase)
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), $"/i \"{path}\" /passive /norestart{MsiFast(restorePoint)}")
            : new ProcessStartInfo(path, ("/passive /norestart " + BundleFast(restorePoint)).Trim());
        psi.UseShellExecute = true;
        psi.Verb = "runas";
        Process.Start(psi);
    }

    // Restore point: the Setup.exe (Burn) creates one before installing, which took 17 s of a 32 s update
    // (Burn log, 21/12). "-disablesystemrestore" is Burn's own switch to skip it; for a bare MSI, MSIFASTINSTALL=1.
    static string BundleFast(bool restorePoint) => restorePoint ? "" : "-disablesystemrestore";
    static string MsiFast(bool restorePoint) => restorePoint ? "" : " MSIFASTINSTALL=1";

    static void RequireHttps(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var u) || u.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException($"Endereço de atualização precisa ser https: {url}");
    }
}
