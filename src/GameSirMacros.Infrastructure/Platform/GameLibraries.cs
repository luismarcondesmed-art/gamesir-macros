using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.Infrastructure.Platform;

/// <summary>
/// Where games are installed on this PC (read-only: registry and launcher manifests): Steam libraries
/// (libraryfolders.vdf), Epic manifests, GOG, EA/Origin, Ubisoft, Battle.net and Riot (uninstall entries), Xbox/Microsoft
/// Store (XboxGames folders, MicrosoftGame.config next to the executable), plus the default folder names of each store.
/// Also the games Windows Game Bar knows (HKCU\System\GameConfigStore). Rebuilt at most every few minutes.
/// </summary>
public sealed partial class GameLibraries(ILogger log)
{
    readonly object gate = new();
    List<(string Root, string Label)> roots = new();
    HashSet<string> windowsGames = new(StringComparer.OrdinalIgnoreCase);
    long rootsAt = long.MinValue, windowsAt = long.MinValue;
    const long RootsEveryMs = 10 * 60_000, WindowsEveryMs = 60_000;

    /// <summary>Default install folders of each store, for libraries the registry does not list.</summary>
    static readonly (string Fragment, string Label)[] Fragments =
    {
        (@"\steamapps\common\", "Steam"), (@"\epic games\", "Epic"), (@"\gog games\", "GOG"), (@"\gog galaxy\games\", "GOG"),
        (@"\xboxgames\", "Xbox"), (@"\ubisoft game launcher\games\", "Ubisoft"), (@"\ubisoft\ubisoft game launcher\games\", "Ubisoft"),
        (@"\ea games\", "EA"), (@"\origin games\", "EA"), (@"\riot games\", "Riot"), (@"\amazon games\library\", "Amazon"),
        (@"\itch\apps\", "itch.io"), (@"\heroic\", "Heroic"), (@"\rockstar games\", "Rockstar"), (@"\battlestate games\", "Battlestate"),
    };

    /// <summary>Library the executable belongs to ("Steam", "Epic", "Xbox"…), or null.</summary>
    public string? LibraryOf(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var p = path.Replace('/', '\\');
        foreach (var (root, label) in Roots())
            if (p.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return label;
        foreach (var (frag, label) in Fragments)
            if (p.Contains(frag, StringComparison.OrdinalIgnoreCase)) return label;
        if (HasGameConfig(p)) return p.Contains(@"\windowsapps\", StringComparison.OrdinalIgnoreCase) ? "Microsoft Store" : "Xbox";
        return null;
    }

    /// <summary>Folder name of the game inside its library ("ELDEN RING"), when the path shows it.</summary>
    public static string? TitleFromPath(string? path)
    {
        if (path is null) return null;
        var m = LibraryFolder().Match(path);
        return m.Success ? m.Groups[1].Value : null;
    }

    [GeneratedRegex(@"\\(?:steamapps\\common|epic games|gog games|xboxgames|riot games|ea games|origin games|ubisoft game launcher\\games)\\([^\\]+)\\", RegexOptions.IgnoreCase)]
    private static partial Regex LibraryFolder();

    /// <summary>GDK games (Xbox app, Microsoft Store, XboxGames) ship a MicrosoftGame.config next to the executable or a few folders up.</summary>
    static bool HasGameConfig(string exePath)
    {
        try
        {
            var dir = Path.GetDirectoryName(exePath);
            for (int i = 0; i < 4 && dir is not null; i++, dir = Path.GetDirectoryName(dir))
                if (File.Exists(Path.Combine(dir, "MicrosoftGame.config"))) return true;
        }
        catch { /* access denied (WindowsApps) */ }
        return false;
    }

    /// <summary>Windows Game Bar lists this executable as a game.</summary>
    public bool KnownByWindows(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;
        lock (gate)
        {
            long now = Environment.TickCount64;
            bool hit = windowsGames.Contains(path);
            // a game Game Bar met for the first time is added while it runs: look again on a miss, at most once a minute
            if (!hit && now - windowsAt > WindowsEveryMs) { windowsGames = ReadGameConfigStore(); windowsAt = now; hit = windowsGames.Contains(path); }
            return hit;
        }
    }

    HashSet<string> ReadGameConfigStore()
    {
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var children = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore\Children");
            if (children is null) return set;
            foreach (var name in children.GetSubKeyNames())
            {
                using var k = children.OpenSubKey(name);
                if (k?.GetValue("MatchedExeFullPath") is string p && p.Length > 0) set.Add(p);
            }
        }
        catch (Exception ex) { log.LogDebug(ex, "GameConfigStore ilegível"); }
        return set;
    }

    List<(string Root, string Label)> Roots()
    {
        lock (gate)
        {
            long now = Environment.TickCount64;
            if (now - rootsAt < RootsEveryMs) return roots;
            rootsAt = now;
            roots = Build();
            log.LogInformation("Bibliotecas de jogos: {Roots}", roots.Count == 0 ? "nenhuma encontrada" : string.Join(" · ", roots.GroupBy(r => r.Label).Select(g => $"{g.Key} ({g.Count()})")));
            log.LogDebug("Pastas de jogos: {Roots}", string.Join("; ", roots.Select(r => r.Root)));
            return roots;
        }
    }

    List<(string, string)> Build()
    {
        var list = new List<(string, string)>();
        void Add(string? dir, string label)
        {
            if (string.IsNullOrWhiteSpace(dir)) return;
            try
            {
                var full = Path.GetFullPath(dir.Trim().Trim('"').Replace('/', '\\'));
                if (full.Length <= 3) return; // a drive root would make everything a game
                if (!full.EndsWith('\\')) full += '\\';
                if (!list.Any(r => r.Item1.Equals(full, StringComparison.OrdinalIgnoreCase))) list.Add((full, label));
            }
            catch { /* malformed path in a manifest */ }
        }
        Try(() =>
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (k?.GetValue("SteamPath") is not string steam) return;
            Add(Path.Combine(steam, "steamapps", "common"), "Steam");
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                    Add(Path.Combine(m.Groups[1].Value.Replace(@"\\", @"\"), "steamapps", "common"), "Steam");
        });
        Try(() =>
        {
            var manifests = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data\Manifests");
            if (!Directory.Exists(manifests)) return;
            foreach (var f in Directory.EnumerateFiles(manifests, "*.item"))
                Try(() =>
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(f));
                    if (doc.RootElement.TryGetProperty("InstallLocation", out var loc)) Add(loc.GetString(), "Epic");
                });
        });
        Try(() => ForEachSubKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games", k => Add(k.GetValue("path") as string, "GOG")));
        Try(() => ForEachSubKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs", k => Add(k.GetValue("InstallDir") as string, "Ubisoft")));
        Try(() => ForEachSubKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\EA Games", k => Add(k.GetValue("Install Dir") as string, "EA")));
        Try(() => ForEachSubKey(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Origin Games", k => Add(k.GetValue("InstallDir") as string, "EA")));
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
            foreach (var uninstall in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall" })
                Try(() => ForEachSubKey(hive, uninstall, k =>
                {
                    var publisher = k.GetValue("Publisher") as string ?? "";
                    var label = publisher.StartsWith("Blizzard", StringComparison.OrdinalIgnoreCase) ? "Battle.net"
                              : publisher.StartsWith("Riot Games", StringComparison.OrdinalIgnoreCase) ? "Riot" : null;
                    var name = k.GetValue("DisplayName") as string ?? "";
                    if (label is null || name.Contains("Battle.net", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Riot Client", StringComparison.OrdinalIgnoreCase)) return;
                    Add(k.GetValue("InstallLocation") as string, label);
                }));
        Try(() =>
        {
            foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady))
                if (Directory.Exists(Path.Combine(d.RootDirectory.FullName, "XboxGames"))) Add(Path.Combine(d.RootDirectory.FullName, "XboxGames"), "Xbox");
        });
        return list;
    }

    static void ForEachSubKey(RegistryKey hive, string path, Action<RegistryKey> each)
    {
        using var parent = hive.OpenSubKey(path);
        if (parent is null) return;
        foreach (var name in parent.GetSubKeyNames())
        {
            using var k = parent.OpenSubKey(name);
            if (k is not null) each(k);
        }
    }

    void Try(Action a)
    {
        try { a(); }
        catch (Exception ex) { log.LogDebug(ex, "Leitura de biblioteca de jogos falhou"); }
    }
}
