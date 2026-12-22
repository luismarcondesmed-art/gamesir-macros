using System.Text.Json;
using System.Text.Json.Serialization;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Persistence;

/// <summary>
/// Settings in %APPDATA%\GameSirMacros\settings.json. Saving writes a temp file, flushes it to disk and swaps it in
/// with File.Replace, so a crash or power loss leaves either the old or the new file, never half of one. Backups:
/// <c>.bak</c> = the previous save, <c>.bak2</c>/<c>.bak3</c> = older copies rotated at most every 6 hours (so a bad
/// value saved many times in a row cannot push out every good copy). A file that does not parse is kept as
/// <c>.corrompido-*</c> and the newest good backup is restored in its place.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameSirMacros");
    static readonly TimeSpan RotateEvery = TimeSpan.FromHours(6);
    readonly ILogger<JsonSettingsStore> log;
    readonly string dir;

    public JsonSettingsStore(ILogger<JsonSettingsStore> log) : this(log, Folder) { }
    /// <summary>Tests: settings in another folder.</summary>
    public JsonSettingsStore(ILogger<JsonSettingsStore> log, string folder) { this.log = log; dir = folder; }

    /// <summary>Where the last <see cref="Load"/> came from ("settings.json", "settings.json.bak2"…, or "padrão").</summary>
    public string? LoadedFrom { get; private set; }
    static readonly JsonSerializerOptions options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string Location => Path.Combine(dir, "settings.json");
    IEnumerable<string> Candidates => new[] { Location, Location + ".bak", Location + ".bak2", Location + ".bak3" };

    /// <summary>One profile as a shareable .json file (no app settings, no keys).</summary>
    public static void ExportProfile(Profile p, string path) => File.WriteAllText(path, JsonSerializer.Serialize(new ProfileFile { Profile = p }, options));

    /// <summary>Reads a file written by <see cref="ExportProfile"/>; throws when it is not one.</summary>
    public static Profile ImportProfile(string path)
    {
        var f = JsonSerializer.Deserialize<ProfileFile>(File.ReadAllText(path), options);
        if (f?.Format != ProfileFile.Kind || f.Profile is null) throw new InvalidDataException("Este arquivo não é um perfil do GameSir Macros.");
        f.Profile.Normalize();
        return f.Profile;
    }

    sealed class ProfileFile
    {
        public const string Kind = "GameSirMacros.Profile/1";
        public string Format { get; set; } = Kind;
        public Profile? Profile { get; set; }
    }

    public AppSettings Load()
    {
        bool mainBad = false, locked = false;
        foreach (var path in Candidates)
        {
            if (!File.Exists(path)) continue;
            try
            {
                var text = ReadWithRetry(path);
                var s = JsonSerializer.Deserialize<AppSettings>(text, options) ?? throw new JsonException("vazio");
                s.Normalize();
                LoadedFrom = Path.GetFileName(path);
                log.LogInformation("Configuração carregada de {Path}: perfil ativo {P}, setup {Setup}, macros {On}", path, s.ActiveProfile + 1, s.SetupCompleted ? "concluído" : "pendente", s.MacrosEnabled ? "ligadas" : "desligadas");
                if (path != Location && !locked)
                {
                    // Put the good copy back as settings.json now: otherwise the next save would move the corrupt file
                    // into .bak, over the only good backup.
                    try { WriteAtomic(text, rotate: false); log.LogWarning("Configuração restaurada do backup {Backup}{Why}", Path.GetFileName(path), mainBad ? " (o arquivo principal estava corrompido)" : " (o arquivo principal não existia)"); }
                    catch (Exception ex) { log.LogError(ex, "Falha ao restaurar a configuração do backup"); }
                }
                return s;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Held by another program (antivirus, backup), not damaged: use the backup for now, but leave the file alone.
                // It used to be treated as corrupt and replaced by an older backup.
                locked = true;
                log.LogError(ex, "Não foi possível ler {Path} (em uso por outro programa)", path);
            }
            catch (Exception ex)
            {
                if (path == Location) mainBad = true;
                log.LogError(ex, "Configuração inválida em {Path}", path);
                try { File.Move(path, path + ".corrompido-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { /* best effort */ }
            }
        }
        LoadedFrom = "padrão";
        log.LogInformation("Nenhuma configuração encontrada; usando padrão");
        return AppSettings.CreateDefault();
    }

    /// <summary>Reads the file, waiting up to ~1 s for another program to let go of it.</summary>
    static string ReadWithRetry(string path)
    {
        for (int attempt = 1; ; attempt++)
            try { return File.ReadAllText(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && attempt < 10) { Thread.Sleep(100); }
    }

    public void Save(AppSettings settings)
    {
        var json = JsonSerializer.Serialize(settings, options);
        WriteAtomic(json, rotate: true);
        log.LogDebug("Configuração salva ({Bytes} bytes)", json.Length);
    }

    void WriteAtomic(string json, bool rotate)
    {
        Directory.CreateDirectory(dir);
        var tmp = Location + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.WriteThrough))
        using (var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
        {
            w.Write(json);
            w.Flush();
            fs.Flush(flushToDisk: true);
        }
        if (rotate) RotateOlderBackups();
        if (File.Exists(Location))
        {
            try { File.Replace(tmp, Location, Location + ".bak", ignoreMetadataErrors: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // File.Replace can fail on some file systems / when an antivirus holds the file: fall back to copy + move
                File.Copy(Location, Location + ".bak", overwrite: true);
                File.Move(tmp, Location, overwrite: true);
            }
        }
        else File.Move(tmp, Location);
    }

    /// <summary>.bak → .bak2 → .bak3, at most every 6 hours.</summary>
    void RotateOlderBackups()
    {
        try
        {
            string bak = Location + ".bak", bak2 = Location + ".bak2", bak3 = Location + ".bak3";
            if (!File.Exists(bak)) return;
            if (File.Exists(bak2) && DateTime.UtcNow - File.GetLastWriteTimeUtc(bak2) < RotateEvery) return;
            if (File.Exists(bak2)) File.Copy(bak2, bak3, overwrite: true);
            File.Copy(bak, bak2, overwrite: true);
            File.SetLastWriteTimeUtc(bak2, DateTime.UtcNow);
        }
        catch (Exception ex) { log.LogDebug(ex, "Rotação dos backups da configuração falhou"); }
    }

    public static string Serialize(AppSettings s) => JsonSerializer.Serialize(s, options);

    public static AppSettings Deserialize(string json)
    {
        var s = JsonSerializer.Deserialize<AppSettings>(json, options) ?? throw new JsonException("vazio");
        s.Normalize();
        return s;
    }
}
