namespace GameSirMacros.Core.Engine;

/// <summary>What is known about the app in front, gathered by the platform detector.</summary>
public sealed record GameSignals
{
    /// <summary>Executable name, lowercase with ".exe".</summary>
    public string Exe { get; init; } = "";
    public string? Path { get; init; }
    /// <summary>GameSir Macros itself (window or agent).</summary>
    public bool IsSelf { get; init; }
    /// <summary>User rule: true = always a game, false = never, null = automatic.</summary>
    public bool? UserRule { get; init; }
    /// <summary>Name of the profile whose games list holds this executable, or null.</summary>
    public string? Profile { get; init; }
    /// <summary>Store/launcher library the executable lives in ("Steam", "Epic", "Xbox"…), or null.</summary>
    public string? Library { get; init; }
    /// <summary>Windows Game Bar knows it as a game (GameConfigStore).</summary>
    public bool KnownByWindows { get; init; }
    /// <summary>Direct3D, DXGI, Vulkan or OpenGL loaded; null = modules could not be read (protected process).</summary>
    public bool? GraphicsModules { get; init; }
    /// <summary>XInput, GameInput, DirectInput or Windows.Gaming.Input loaded; null = could not be read.</summary>
    public bool? ControllerModules { get; init; }
    /// <summary>The window covers the whole monitor (exclusive or borderless full screen).</summary>
    public bool FullScreen { get; init; }
}

/// <param name="IsGame">Treat as a game.</param>
/// <param name="Score">Heuristic points (rules and libraries count as the threshold).</param>
/// <param name="Reason">Short pt-BR text of what decided it ("biblioteca Steam", "tela cheia + Direct3D"…).</param>
/// <param name="Final">The verdict does not depend on things that change while the game loads (can be cached).</param>
public sealed record GameVerdict(bool IsGame, int Score, string Reason, bool Final);

/// <summary>
/// Decides whether the app in front is a game, from strongest to weakest signal:
/// user rule → GameSir Macros itself → known non-games (browsers, launchers, shell, IDEs, chat) → per-game profile →
/// game library → Windows Game Bar → heuristics (graphics + controller modules + full screen).
/// </summary>
public static class GameScoring
{
    public const int Threshold = 3;

    /// <summary>Never games, whatever else they look like (browsers play WebGL full screen, launchers use D3D…).</summary>
    static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        // shell and Windows
        "explorer.exe", "systemsettings.exe", "taskmgr.exe", "mmc.exe", "control.exe", "notepad.exe", "cmd.exe", "powershell.exe", "pwsh.exe",
        "windowsterminal.exe", "conhost.exe", "openconsole.exe", "regedit.exe", "snippingtool.exe", "screenclippinghost.exe", "photos.exe", "microsoft.photos.exe",
        "mspaint.exe", "calculatorapp.exe", "wordpad.exe", "msedgewebview2.exe", "rundll32.exe", "dllhost.exe", "winword.exe", "excel.exe", "powerpnt.exe",
        "outlook.exe", "olk.exe", "onenote.exe", "msteams.exe", "ms-teams.exe", "teams.exe", "lockapp.exe", "logonui.exe", "consent.exe",
        // browsers
        "chrome.exe", "msedge.exe", "firefox.exe", "opera.exe", "opera_gx.exe", "brave.exe", "vivaldi.exe", "arc.exe", "iexplore.exe", "zen.exe", "librewolf.exe",
        // launchers and stores (their windows, not the games they start)
        "steam.exe", "steamwebhelper.exe", "epicgameslauncher.exe", "epicwebhelper.exe", "galaxyclient.exe", "gog galaxy.exe", "eadesktop.exe", "origin.exe",
        "upc.exe", "ubisoftconnect.exe", "battle.net.exe", "battle.net launcher.exe", "riotclientux.exe", "riotclientservices.exe", "xboxpcapp.exe",
        "xboxapp.exe", "gamingservices.exe", "playnite.desktopapp.exe", "playnite.fullscreenapp.exe", "heroicgameslauncher.exe", "itch.exe", "amazon games ui.exe",
        "rockstarlauncher.exe", "launcher.exe", "ea app.exe", "winstore.app.exe", "gamesir nexus.exe", "gamesirnexus.exe", "gamesir connect.exe",
        // chat, streaming, media
        "discord.exe", "discordptb.exe", "discordcanary.exe", "slack.exe", "telegram.exe", "whatsapp.exe", "signal.exe", "zoom.exe", "skype.exe",
        "obs64.exe", "obs32.exe", "streamlabs obs.exe", "spotify.exe", "vlc.exe", "mpc-hc64.exe", "mpc-be64.exe", "mpv.exe", "potplayermini64.exe",
        "wmplayer.exe", "music.ui.exe", "video.ui.exe", "netflix.exe", "applemusic.exe",
        // development and creative tools
        "devenv.exe", "code.exe", "code - insiders.exe", "cursor.exe", "rider64.exe", "idea64.exe", "pycharm64.exe", "clion64.exe", "webstorm64.exe",
        "studio64.exe", "sublime_text.exe", "notepad++.exe", "unity.exe", "unityhub.exe", "unrealeditor.exe", "ue4editor.exe", "godot.exe", "blender.exe",
        "photoshop.exe", "illustrator.exe", "afterfx.exe", "premiere pro.exe", "resolve.exe", "figma.exe", "claude.exe", "chatgpt.exe",
        // controller and overlay tools
        "ds4windows.exe", "dsx.exe", "x360ce.exe", "antimicrox.exe", "msiafterburner.exe", "rtss.exe", "nvidia app.exe", "nvcontainer.exe", "radeonsoftware.exe",
    };

    /// <summary>Windows surfaces that pop over a game for a moment (Start, search, Game Bar, notifications, the touch keyboard):
    /// the previous verdict is kept while they are in front.</summary>
    static readonly HashSet<string> Neutral = new(StringComparer.OrdinalIgnoreCase)
    {
        "searchhost.exe", "searchapp.exe", "startmenuexperiencehost.exe", "shellexperiencehost.exe", "shellhost.exe", "textinputhost.exe",
        "applicationframehost.exe", "dwm.exe", "gamebar.exe", "gamebarftserver.exe", "gamebarpresencewriter.exe", "idle.exe",
        "windowsinternal.composableshell.experiences.textinput.inputapp.exe", "widgets.exe", "notificationcenter.exe", "quickassist.exe",
    };

    /// <summary>Shell surfaces over a game (keep the current state instead of deciding again).</summary>
    public static bool IsNeutral(string? exe) => exe is null || Neutral.Contains(exe);

    /// <summary>On the built-in "never a game" list.</summary>
    public static bool IsKnownNonGame(string? exe) => exe is not null && NotGames.Contains(exe);

    public static GameVerdict Evaluate(GameSignals s)
    {
        if (s.UserRule == false) return new(false, 0, "lista \"nunca é jogo\"", true);
        if (s.IsSelf) return new(false, 0, "GameSir Macros", true);
        if (s.UserRule == true) return new(true, Threshold, "lista \"sempre é jogo\"", true);
        if (NotGames.Contains(s.Exe)) return new(false, 0, "app conhecido (não é jogo)", true);
        if (s.Profile is not null) return new(true, Threshold, $"jogo do perfil \"{s.Profile}\"", true);
        if (s.Library is not null) return new(true, Threshold, "biblioteca " + s.Library, true);
        if (s.KnownByWindows) return new(true, Threshold, "reconhecido pelo Windows (Game Bar)", true);

        int score = 0;
        var why = new List<string>();
        if (s.GraphicsModules == true) { score++; why.Add("Direct3D/Vulkan/OpenGL"); }
        if (s.ControllerModules == true) { score++; why.Add("lê controle (XInput/GameInput)"); }
        if (s.FullScreen) { score++; why.Add("tela cheia"); }
        bool game = score >= Threshold;
        string reason = why.Count == 0 ? "nenhum sinal de jogo" : string.Join(" + ", why);
        if (!game && why.Count > 0) reason += $" ({score}/{Threshold})";
        if (s.GraphicsModules is null && s.ControllerModules is null) reason += "; módulos protegidos";
        return new(game, score, reason, false);
    }
}

/// <summary>
/// Debounces the "game in front" state: a change must hold for a moment before it counts (alt-tab through the
/// task switcher, a launcher splash or a loading window do not flip macros on and off). Pure, clocked by the caller.
/// </summary>
public sealed class GameGate
{
    public int EnterDelayMs { get; init; } = 800;
    public int LeaveDelayMs { get; init; } = 1500;
    /// <summary>A game that was active within this time is re-entered at once (alt-tab back): the back buttons would
    /// otherwise reach the game as plain keys for the whole enter delay.</summary>
    public int RecentGameMs { get; init; } = 30 * 60_000;

    readonly Dictionary<string, long> recent = new(StringComparer.OrdinalIgnoreCase);

    public bool Active { get; private set; }
    /// <summary>Game executable while active.</summary>
    public string? Game { get; private set; }
    public string? Reason { get; private set; }

    bool pendingGame;
    string? pendingExe, pendingReason;
    long pendingSince = -1;

    /// <summary>Clock time when a pending change will be committed, or null.</summary>
    public long? DueAt => pendingSince < 0 ? null : pendingSince + (pendingGame ? EnterDelayMs : LeaveDelayMs);

    /// <summary>Feeds the latest verdict (call again with the same values to let a pending change mature). True when <see cref="Active"/> or <see cref="Game"/> changed.</summary>
    public bool Update(long now, bool isGame, string? exe, string? reason = null)
    {
        if (isGame == Active && (!isGame || string.Equals(exe, Game, StringComparison.OrdinalIgnoreCase)))
        {
            pendingSince = -1; // back to the committed state: nothing pending
            if (isGame) Reason = reason ?? Reason;
            return false;
        }
        // From one game straight to another: no reason to drop the macros in between.
        if (isGame && Active)
        {
            Game = exe; Reason = reason; pendingSince = -1;
            return true;
        }
        if (pendingSince < 0 || pendingGame != isGame || !string.Equals(pendingExe, exe, StringComparison.OrdinalIgnoreCase))
        {
            pendingGame = isGame; pendingExe = exe; pendingReason = reason; pendingSince = now;
        }
        bool known = isGame && exe is not null && recent.TryGetValue(exe, out var seen) && now - seen < RecentGameMs;
        if (!known && now - pendingSince < (isGame ? EnterDelayMs : LeaveDelayMs)) return false;
        if (!isGame && Game is not null) recent[Game] = now; // leaving: remember the game for a quick return
        Active = isGame;
        Game = isGame ? exe : null;
        Reason = pendingReason;
        pendingSince = -1;
        return true;
    }

    /// <summary>Immediate change (a user rule for the app in front, or turning detection off).</summary>
    public void Force(bool isGame, string? exe, string? reason)
    {
        if (!isGame && Game is not null) recent.Remove(Game); // a user rule said "not a game": no quick return
        Active = isGame; Game = isGame ? exe : null; Reason = reason; pendingSince = -1;
    }
}
