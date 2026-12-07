using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.Infrastructure.Nexus;

/// <summary>Controller artwork resolved from the user's local GameSir Nexus install.</summary>
public sealed record ControllerArt(string ProductType, string Color, string? Front, string? PaddleLeft, string? PaddleRight)
{
    public bool HasFront => Front is not null && File.Exists(Front);
}

/// <summary>
/// Finds the artwork GameSir Nexus itself shows for the connected controller (model + faceplate colour),
/// reading the installed Nexus package in place (read-only, nothing is copied or redistributed).
/// </summary>
public sealed class NexusAssets(ILogger<NexusAssets> log)
{
    public const string PackageFamily = "GuangzhouChickenRunNetwor.16460D2A87234_0zmrycy25r4k8";
    ControllerArt? cached;

    public string? InstallLocation
    {
        get
        {
            try
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var pkg = pm.FindPackagesForUser(string.Empty, PackageFamily).FirstOrDefault();
                return pkg?.InstalledLocation.Path;
            }
            catch (Exception ex)
            {
                log.LogWarning(ex, "Não foi possível localizar o pacote do Nexus");
                return null;
            }
        }
    }

    public string? NexusVersion
    {
        get
        {
            try
            {
                var pm = new Windows.Management.Deployment.PackageManager();
                var v = pm.FindPackagesForUser(string.Empty, PackageFamily).FirstOrDefault()?.Id.Version;
                return v is null ? null : $"{v.Value.Major}.{v.Value.Minor}.{v.Value.Build}.{v.Value.Revision}";
            }
            catch { return null; }
        }
    }

    /// <summary>Model and faceplate Nexus last detected (its own local storage). Defaults to G7Pro/Black.</summary>
    public (string Product, string Color) DetectModel()
    {
        try
        {
            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Packages", PackageFamily, "LocalState", "EBWebView", "Default", "Local Storage", "leveldb");
            if (Directory.Exists(dir))
            {
                foreach (var f in Directory.EnumerateFiles(dir).Where(f => f.EndsWith(".log") || f.EndsWith(".ldb")).OrderByDescending(File.GetLastWriteTimeUtc))
                {
                    string text;
                    using (var fs = new FileStream(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                    using (var r = new StreamReader(fs, Encoding.UTF8)) text = r.ReadToEnd();
                    var m = Regex.Matches(text, @"""productType"":""(\w+)"",""assetsFolder"":""(\w+)""");
                    if (m.Count > 0)
                    {
                        var last = m[^1];
                        log.LogInformation("Nexus: modelo {P}, acabamento {C} (de {File})", last.Groups[1].Value, last.Groups[2].Value, Path.GetFileName(f));
                        return (last.Groups[1].Value, last.Groups[2].Value);
                    }
                }
            }
        }
        catch (Exception ex) { log.LogWarning(ex, "Falha ao ler o modelo do controle no Nexus"); }
        log.LogInformation("Modelo do controle não encontrado no Nexus; usando G7Pro/Black");
        return ("G7Pro", "Black");
    }

    public ControllerArt Resolve()
    {
        if (cached is not null) return cached;
        var (product, color) = DetectModel();
        var loc = InstallLocation;
        if (loc is null) { log.LogInformation("GameSir Nexus não instalado; usando desenho vetorial"); return cached = new(product, color, null, null, null); }
        try
        {
            var web = Path.Combine(loc, "Web");
            var bundle = Directory.EnumerateFiles(Path.Combine(web, "js"), "app.*.js").FirstOrDefault();
            if (bundle is null) throw new FileNotFoundException("bundle do Nexus não encontrado");
            var js = File.ReadAllText(bundle);
            string? Asset(string name)
            {
                var key = Regex.Match(js, $@"""\./{Regex.Escape(product)}/{Regex.Escape(color)}/{name}\.png"":""([0-9a-f]+)""");
                if (!key.Success) return null;
                var mod = Regex.Match(js, "[,{]\"?" + key.Groups[1].Value + @"""?:function\(e,t(?:,i)?\)\{e\.exports=i\.p\+""([^""]+)""\}");
                if (!mod.Success) return null;
                var path = Path.Combine(web, mod.Groups[1].Value.Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(path) ? path : null;
            }
            var art = new ControllerArt(product, color, Asset("FullCover"), Asset("L4"), Asset("R4"));
            log.LogInformation("Arte do controle (Nexus {V}): frente {F}, pás {L}/{R}", NexusVersion, art.Front is null ? "—" : Path.GetFileName(art.Front),
                art.PaddleLeft is null ? "—" : Path.GetFileName(art.PaddleLeft), art.PaddleRight is null ? "—" : Path.GetFileName(art.PaddleRight));
            return cached = art;
        }
        catch (Exception ex)
        {
            log.LogWarning(ex, "Não foi possível ler a arte do controle no Nexus; usando desenho vetorial");
            return cached = new(product, color, null, null, null);
        }
    }
}
