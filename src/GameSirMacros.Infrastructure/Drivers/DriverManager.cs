using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using GameSirMacros.Infrastructure.Native;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.Infrastructure.Drivers;

public enum DriverKind { ViGEmBus, HidHide }

public sealed record DriverInfo(DriverKind Kind, bool Installed, bool Running, string? Version);

public sealed record InstallProgress(string Stage, double? Fraction = null);

public sealed class DriverInstallException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>
/// Detects and installs the Nefarius drivers. Installers are fetched from the official GitHub
/// releases, Authenticode-verified (must be signed by Nefarius) and run elevated via UAC.
/// </summary>
public sealed class DriverManager(ILogger<DriverManager> log)
{
    static readonly HttpClient http = CreateHttp();

    sealed record Source(string Repo, string AssetPattern, string FallbackUrl, string Service);

    static readonly Dictionary<DriverKind, Source> sources = new()
    {
        [DriverKind.ViGEmBus] = new("nefarius/ViGEmBus", @"ViGEmBus_[\d.]+_x64_x86_arm64\.exe$",
            "https://github.com/nefarius/ViGEmBus/releases/download/v1.22.0/ViGEmBus_1.22.0_x64_x86_arm64.exe", "ViGEmBus"),
        [DriverKind.HidHide] = new("nefarius/HidHide", @"HidHide_[\d.]+_x64\.exe$",
            "https://github.com/nefarius/HidHide/releases/download/v1.5.230.0/HidHide_1.5.230_x64.exe", "HidHide"),
    };

    static HttpClient CreateHttp()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        h.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("GameSirMacros", "2.0"));
        return h;
    }

    public DriverInfo GetStatus(DriverKind kind, bool quiet = false)
    {
        var svc = sources[kind].Service;
        using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\{svc}");
        bool installed = key is not null;
        string? version = null;
        bool running = false;
        if (installed)
        {
            var image = key!.GetValue("ImagePath") as string;
            var path = ResolveDriverPath(image);
            if (path is not null && File.Exists(path)) version = FileVersionInfo.GetVersionInfo(path).FileVersion;
            try
            {
                using var sc = new System.ServiceProcess.ServiceController(svc);
                running = sc.Status == System.ServiceProcess.ServiceControllerStatus.Running;
            }
            catch (Exception) { running = false; }
        }
        var info = new DriverInfo(kind, installed, running, version);
        log.Log(quiet ? LogLevel.Debug : LogLevel.Information, "Driver {Kind}: {Installed}, {Running}, versão {Version}", kind, installed ? "instalado" : "não instalado", running ? "rodando" : "parado", version ?? "?");
        return info;
    }

    static string? ResolveDriverPath(string? image)
    {
        if (string.IsNullOrEmpty(image)) return null;
        image = image.Replace(@"\SystemRoot\", Environment.GetFolderPath(Environment.SpecialFolder.Windows) + @"\", StringComparison.OrdinalIgnoreCase);
        if (image.StartsWith(@"System32\", StringComparison.OrdinalIgnoreCase)) image = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), image);
        if (image.StartsWith(@"\??\")) image = image[4..];
        return image;
    }

    public async Task<bool> InstallAsync(DriverKind kind, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var src = sources[kind];
        log.LogInformation("=== Instalação de {Kind} ===", kind);
        progress.Report(new("Procurando a versão oficial…"));
        var url = await LatestAssetUrlAsync(src, ct).ConfigureAwait(false);

        var dir = Path.Combine(Path.GetTempPath(), "GameSirMacros", "installers", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(new Uri(url).LocalPath));
        try
        {
            progress.Report(new("Baixando…", 0));
            await DownloadAsync(url, file, progress, ct).ConfigureAwait(false);

            progress.Report(new("Verificando assinatura…"));
            VerifySignature(file);

            progress.Report(new("Confirme a permissão do Windows…"));
            var exit = await RunElevatedAsync(file, "/passive /norestart", ct).ConfigureAwait(false);
            bool rebootNeeded = exit == 3010;
            if (exit != 0 && !rebootNeeded)
                throw new DriverInstallException($"O instalador terminou com código {exit}.");

            progress.Report(new("Conferindo…"));
            await Task.Delay(1500, ct).ConfigureAwait(false);
            var st = GetStatus(kind);
            if (!st.Installed) throw new DriverInstallException("O driver não aparece como instalado.");
            log.LogInformation("{Kind} instalado com sucesso (versão {V}){Reboot}", kind, st.Version, rebootNeeded ? ", requer reinício" : "");
            return rebootNeeded;
        }
        finally
        {
            try { Directory.Delete(dir, true); } catch (Exception ex) { log.LogDebug(ex, "Não foi possível apagar {Dir}", dir); }
        }
    }

    async Task<string> LatestAssetUrlAsync(Source src, CancellationToken ct)
    {
        try
        {
            var api = $"https://api.github.com/repos/{src.Repo}/releases/latest";
            log.LogInformation("Consultando {Api}", api);
            using var resp = await http.GetAsync(api, ct).ConfigureAwait(false);
            log.LogInformation("GitHub respondeu {Status}", (int)resp.StatusCode);
            resp.EnsureSuccessStatusCode();
            using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
            log.LogInformation("Release mais recente: {Tag}", doc.RootElement.GetProperty("tag_name").GetString());
            foreach (var a in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                var u = a.GetProperty("browser_download_url").GetString();
                if (u is not null && Regex.IsMatch(u, src.AssetPattern, RegexOptions.IgnoreCase)) { log.LogInformation("Instalador: {Url}", u); return u; }
            }
            log.LogWarning("Nenhum instalador compatível na release; usando o endereço conhecido");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.LogWarning(ex, "Falha ao consultar o GitHub; usando o endereço conhecido");
        }
        log.LogInformation("Instalador: {Url}", src.FallbackUrl);
        return src.FallbackUrl;
    }

    async Task DownloadAsync(string url, string file, IProgress<InstallProgress> progress, CancellationToken ct)
    {
        var host = new Uri(url).Host;
        if (!host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
            throw new DriverInstallException($"Endereço de download inesperado: {host}");
        using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        var finalHost = resp.RequestMessage?.RequestUri?.Host ?? "";
        log.LogInformation("Download HTTP {Status} de {Host}, {Len} bytes", (int)resp.StatusCode, finalHost, resp.Content.Headers.ContentLength);
        if (!(finalHost.EndsWith("github.com", StringComparison.OrdinalIgnoreCase) || finalHost.EndsWith("githubusercontent.com", StringComparison.OrdinalIgnoreCase)))
            throw new DriverInstallException($"Redirecionamento inesperado para {finalHost}");
        resp.EnsureSuccessStatusCode();
        var total = resp.Content.Headers.ContentLength;
        await using (var input = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
        await using (var output = File.Create(file))
        {
            var buf = new byte[81920];
            long read = 0;
            int n;
            while ((n = await input.ReadAsync(buf, ct).ConfigureAwait(false)) > 0)
            {
                await output.WriteAsync(buf.AsMemory(0, n), ct).ConfigureAwait(false);
                read += n;
                if (total > 0) progress.Report(new("Baixando…", (double)read / total.Value));
            }
        }
        await using var fs = File.OpenRead(file);
        var sha = Convert.ToHexString(await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false));
        log.LogInformation("Baixado {File} ({Size} bytes, SHA-256 {Sha})", Path.GetFileName(file), new FileInfo(file).Length, sha);
    }

    public void VerifySignature(string file)
    {
        var fileInfo = new Win32.WINTRUST_FILE_INFO { cbStruct = (uint)Marshal.SizeOf<Win32.WINTRUST_FILE_INFO>(), pcwszFilePath = file };
        var pFile = Marshal.AllocHGlobal(Marshal.SizeOf(fileInfo));
        try
        {
            Marshal.StructureToPtr(fileInfo, pFile, false);
            var data = new Win32.WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<Win32.WINTRUST_DATA>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = pFile,
                dwStateAction = 0,
                dwProvFlags = 0x80,      // WTD_REVOCATION_CHECK_NONE
            };
            var action = Win32.WINTRUST_ACTION_GENERIC_VERIFY_V2;
            int r = Win32.WinVerifyTrust(new IntPtr(-1), ref action, ref data);
            log.LogInformation("WinVerifyTrust: 0x{R:X8}", r);
            if (r != 0) throw new DriverInstallException($"A assinatura digital do instalador é inválida (0x{r:X8}).");
        }
        finally { Marshal.FreeHGlobal(pFile); }

#pragma warning disable SYSLIB0057
        var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
        log.LogInformation("Assinado por: {Subject} (válido até {Until:yyyy-MM-dd}, {Thumb})", cert.Subject, cert.NotAfter, cert.Thumbprint);
        if (!cert.Subject.Contains("Nefarius", StringComparison.OrdinalIgnoreCase))
            throw new DriverInstallException("O instalador não foi publicado pela Nefarius.");
    }

    public async Task<int> RunElevatedAsync(string exe, string args, CancellationToken ct)
    {
        log.LogInformation("Executando como administrador: \"{Exe}\" {Args}", exe, args);
        Process? p;
        try
        {
            p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = true, Verb = "runas" });
        }
        catch (Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            log.LogWarning("Permissão de administrador recusada pelo usuário");
            throw new DriverInstallException("A permissão do Windows foi recusada.", ex);
        }
        if (p is null) throw new DriverInstallException("Não foi possível iniciar o instalador.");
        using (p)
        {
            await p.WaitForExitAsync(ct).ConfigureAwait(false);
            log.LogInformation("Processo terminou com código {Code}", p.ExitCode);
            return p.ExitCode;
        }
    }
}
