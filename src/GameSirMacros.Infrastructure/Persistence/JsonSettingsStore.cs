using System.Text.Json;
using System.Text.Json.Serialization;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Persistence;

/// <summary>Settings in %APPDATA%\GameSirMacros\settings.json, written atomically with a backup.</summary>
public sealed class JsonSettingsStore(ILogger<JsonSettingsStore> log) : ISettingsStore
{
    public static readonly string Folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "GameSirMacros");
    static readonly JsonSerializerOptions options = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    public string Location => Path.Combine(Folder, "settings.json");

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
        foreach (var path in new[] { Location, Location + ".bak" })
        {
            if (!File.Exists(path)) continue;
            try
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), options) ?? throw new JsonException("vazio");
                s.Normalize();
                log.LogInformation("Configuração carregada de {Path}: perfil ativo {P}, setup {Setup}, macros {On}", path, s.ActiveProfile + 1, s.SetupCompleted ? "concluído" : "pendente", s.MacrosEnabled ? "ligadas" : "desligadas");
                return s;
            }
            catch (Exception ex)
            {
                log.LogError(ex, "Configuração inválida em {Path}", path);
                try { File.Copy(path, path + ".corrompido-" + DateTime.Now.ToString("yyyyMMddHHmmss"), true); } catch { /* best effort */ }
            }
        }
        log.LogInformation("Nenhuma configuração encontrada; usando padrão");
        return AppSettings.CreateDefault();
    }

    public void Save(AppSettings settings)
    {
        Directory.CreateDirectory(Folder);
        var json = JsonSerializer.Serialize(settings, options);
        var tmp = Location + ".tmp";
        File.WriteAllText(tmp, json);
        if (File.Exists(Location)) File.Replace(tmp, Location, Location + ".bak", true);
        else File.Move(tmp, Location);
        log.LogDebug("Configuração salva ({Bytes} bytes)", json.Length);
    }

    public static string Serialize(AppSettings s) => JsonSerializer.Serialize(s, options);

    public static AppSettings Deserialize(string json)
    {
        var s = JsonSerializer.Deserialize<AppSettings>(json, options) ?? throw new JsonException("vazio");
        s.Normalize();
        return s;
    }
}
