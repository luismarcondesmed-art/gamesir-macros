namespace GameSirMacros.Core.Domain;

public sealed class ButtonBinding
{
    public BackButton Button { get; set; }
    public bool Enabled { get; set; } = true;
    public Macro Macro { get; set; } = new();
}

public sealed class Profile
{
    public string Name { get; set; } = "";
    public List<ButtonBinding> Bindings { get; set; } = new();
    /// <summary>Executables (e.g. "eldenring.exe") that switch to this profile automatically when in front.</summary>
    public List<string> Games { get; set; } = new();
    /// <summary>Back button that, while held, swaps the other buttons to <see cref="ShiftBindings"/> (null = no layer).</summary>
    public BackButton? ShiftButton { get; set; }
    /// <summary>Second layer: used while <see cref="ShiftButton"/> is held.</summary>
    public List<ButtonBinding> ShiftBindings { get; set; } = new();

    public ButtonBinding this[BackButton b] => Bindings.First(x => x.Button == b);
    public ButtonBinding Layer(BackButton b, bool shift) => (shift ? ShiftBindings : Bindings).First(x => x.Button == b);

    /// <summary>True when <paramref name="b"/> has an enabled macro in the normal layer, or in the Shift layer while one is set.</summary>
    public bool Uses(BackButton b) => Bindings.Any(x => x.Button == b && x.Enabled)
        || (ShiftButton is not null && ShiftBindings.Any(x => x.Button == b && x.Enabled));

    public static Profile CreateDefault(string name) => new()
    {
        Name = name,
        Bindings = EmptyBindings(BackButtons.Normal),
        ShiftBindings = EmptyBindings(Enum.GetValues<BackButton>()),
    };

    static List<ButtonBinding> EmptyBindings(IEnumerable<BackButton> slots) => slots
        .Select(b => new ButtonBinding { Button = b, Enabled = false, Macro = new Macro { Name = "Macro " + b } }).ToList();

    /// <summary>Repairs a profile loaded from disk (missing bindings, nulls).</summary>
    public void Normalize()
    {
        Bindings = NormalizeLayer(Bindings, BackButtons.Normal);
        ShiftBindings = NormalizeLayer(ShiftBindings, Enum.GetValues<BackButton>());
        Games = (Games ?? new()).Where(g => !string.IsNullOrWhiteSpace(g)).Select(NormalizeGame).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (ShiftButton is BackButton sb && !BackButtons.Normal.Contains(sb)) ShiftButton = null;
    }

    /// <summary>"C:\Games\Foo.EXE" → "foo.exe".</summary>
    public static string NormalizeGame(string g)
    {
        var name = Path.GetFileName(g.Trim().Trim('"')).ToLowerInvariant();
        return name.EndsWith(".exe") ? name : name + ".exe";
    }

    static List<ButtonBinding> NormalizeLayer(List<ButtonBinding>? Bindings, IReadOnlyCollection<BackButton> slots)
    {
        Bindings = (Bindings ?? new()).Where(x => x is not null && slots.Contains(x.Button)).ToList();
        foreach (var b in slots)
            if (Bindings.All(x => x.Button != b))
                Bindings.Add(new ButtonBinding { Button = b, Enabled = false, Macro = new Macro { Name = "Macro " + b } });
        Bindings = Bindings.GroupBy(x => x.Button).Select(g => g.First()).OrderBy(x => x.Button).ToList();
        foreach (var b in Bindings)
        {
            b.Macro ??= new Macro();
            b.Macro.Steps ??= new();
            if (!Enum.IsDefined(b.Macro.Mode)) b.Macro.Mode = MacroMode.Once;
            b.Macro.RemapTo = (b.Macro.RemapTo ?? new()).Where(Enum.IsDefined).Distinct().ToList();
            if (b.Macro.RemapTo.Count == 0) b.Macro.RemapTo.Add(RemapTarget.A);
            b.Macro.TurboRate = Math.Clamp(b.Macro.TurboRate, 1, 60);
            b.Macro.RepeatDelayMs = Math.Clamp(b.Macro.RepeatDelayMs, 1, 10_000);
        }
        return Bindings;
    }
}

/// <summary>Which keyboard key (virtual-key code) GameSir Nexus sends for each back button.</summary>
public sealed class TriggerMap
{
    public const int NumDivide = 0x6F, NumMultiply = 0x6A, NumSubtract = 0x6D, NumAdd = 0x6B;

    public int L4 { get; set; } = NumDivide;
    public int L5 { get; set; } = NumMultiply;
    public int R4 { get; set; } = NumSubtract;
    public int R5 { get; set; } = NumAdd;
    /// <summary>Share in PC mode sends the Windows screenshot shortcut through the controller's keyboard: its main key.</summary>
    public int Share { get; set; } = PrintScreen;
    public const int PrintScreen = 0x2C;

    public int this[BackButton b]
    {
        get => b switch { BackButton.L4 => L4, BackButton.L5 => L5, BackButton.R4 => R4, BackButton.R5 => R5, BackButton.Share => Share, _ => 0 };
        set { switch (b) { case BackButton.L4: L4 = value; break; case BackButton.L5: L5 = value; break; case BackButton.R4: R4 = value; break; case BackButton.R5: R5 = value; break; case BackButton.Share: Share = value; break; } }
    }

    public BackButton? Resolve(int vk)
    {
        foreach (var b in BackButtons.Paddles) if (this[b] == vk) return b;
        return Share != 0 && Share == vk ? BackButton.Share : null;
    }

    public TriggerMap Clone() => (TriggerMap)MemberwiseClone();
}

public sealed class AppSettings
{
    public const int ProfileCount = 4;
    public const int MinOverlayOpacity = 40;

    /// <summary>4 = 4.1 (vibration and game detection settings). Files without it are treated as older.</summary>
    public const int CurrentSchema = 4;
    public int SchemaVersion { get; set; }
    public bool MacrosEnabled { get; set; } = true;
    public int ActiveProfile { get; set; }
    public List<Profile> Profiles { get; set; } = new();
    public TriggerMap Triggers { get; set; } = new();
    public bool SetupCompleted { get; set; }
    public bool StartWithWindows { get; set; }
    /// <summary>4.0.x switch, kept in step with <see cref="HapticsSettings.Enabled"/> so a downgrade keeps the choice.</summary>
    public bool RumblePassthrough { get; set; } = true;
    /// <summary>Game vibration forwarded to the real controller (grips and triggers).</summary>
    public HapticsSettings Haptics { get; set; } = new();
    /// <summary>Macros and the Nexus keys are only taken while a game is in front.</summary>
    public GameDetectionSettings GameDetection { get; set; } = new();
    /// <summary>What the back buttons do in Windows while no game is in front.</summary>
    public WindowsPaddleSettings WindowsPaddles { get; set; } = new();
    /// <summary>View held + a back button twice: the play just made becomes that button's macro.</summary>
    public bool CaptureLastPlay { get; set; } = true;
    public bool StartMinimized { get; set; } = true;
    /// <summary>When recording: true = any trigger press becomes a full (100%) press; false = keep the real value.</summary>
    public bool RecordTriggersFull { get; set; }
    /// <summary>Recorded trigger values at or above this percent count as full presses.</summary>
    public int FullTriggerThreshold { get; set; } = 95;
    /// <summary>Look for a new version when the background agent starts.</summary>
    public bool CheckUpdatesOnStartup { get; set; } = true;
    /// <summary>Update manifest URL (null = official releases feed).</summary>
    public string? UpdateFeedUrl { get; set; }
    /// <summary>Switch to a profile automatically while one of its games is in front.</summary>
    public bool AutoProfile { get; set; } = true;
    /// <summary>Download updates in the background and install them when the app is closed.</summary>
    public bool AutoUpdate { get; set; } = true;
    /// <summary>Let the installer create a Windows restore point when updating (slow: ~15–20 s). Off by default.</summary>
    public bool RestorePointOnUpdate { get; set; }
    /// <summary>With the controller in Xbox mode the app cannot read it: switch the virtual pad off (games then see
    /// only the real controller, never an idle pad in slot 1) and warn once, until it is back in PC mode.</summary>
    public bool StepAsideInXboxMode { get; set; } = true;
    public AppTheme Theme { get; set; } = AppTheme.System;
    /// <summary>Use the Windows accent colour instead of the GameSir red.</summary>
    public bool UseSystemAccent { get; set; }
    /// <summary>Controller defect correction: D-pad down also reports RB; hide that ghost RB.</summary>
    public bool FixGhostRbOnDpadDown { get; set; } = true;
    /// <summary>Strict ghost-RB correction: RB never passes while ↓ is held or just after it (RB + ↓ combos stop working).</summary>
    public bool GhostRbStrict { get; set; }
    /// <summary>Read the controller at up to 1000 Hz while in use (more CPU) instead of 250 Hz.</summary>
    public bool FastPolling { get; set; }
    /// <summary>Panel over the game pops up briefly when the profile, pause, Shift or recording changes (Ctrl+Shift+G pins it).</summary>
    public bool OverlayEnabled { get; set; } = true;
    /// <summary>Corner of the screen where the panel shows up (up to 4.6 it was always the top centre). Default: bottom left, because
    /// performance bars use the top edge and Windows and Steam notices the bottom right.</summary>
    public OverlayPosition OverlayPosition { get; set; } = OverlayPosition.BottomLeft;
    /// <summary>Opacity of the panel, 40–100 %.</summary>
    public int OverlayOpacity { get; set; } = 70;
    /// <summary>Off: one short line, only for what matters. On: the full panel, also when Shift is held.</summary>
    public bool OverlayDetailed { get; set; }
    /// <summary>Discreet Windows notifications (controller disconnected, low battery, update installed, automatic profile).</summary>
    public bool Notifications { get; set; } = true;
    /// <summary>Version that last ran (agent-owned): tells "updated to X" once.</summary>
    public string? LastRunVersion { get; set; }

    /// <summary>Index of the profile whose games list contains <paramref name="exe"/>, or null.</summary>
    public int? ProfileForGame(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        var name = Profile.NormalizeGame(exe);
        for (int i = 0; i < Profiles.Count; i++)
            if (Profiles[i].Games.Contains(name, StringComparer.OrdinalIgnoreCase)) return i;
        return null;
    }

    public Profile Active => Profiles[Math.Clamp(ActiveProfile, 0, Profiles.Count - 1)];

    public static AppSettings CreateDefault()
    {
        var s = new AppSettings();
        s.Normalize();
        // A ready-to-try example so the editor is never empty on first run.
        var l4 = s.Profiles[0][BackButton.L4];
        l4.Enabled = true;
        l4.Macro = new Macro
        {
            Name = "Pulo duplo",
            Mode = MacroMode.Once,
            Steps = { MacroStep.Tap(PadButtons.A, 60), MacroStep.Wait(120), MacroStep.Tap(PadButtons.A, 60) },
        };
        var r4 = s.Profiles[0][BackButton.R4];
        r4.Enabled = true;
        r4.Macro = new Macro { Name = "Turbo RT", Mode = MacroMode.Turbo, TurboRate = 15, Steps = { MacroStep.Move(PadAxis.RightTrigger, 255, 30) } };
        return s;
    }

    public void Normalize()
    {
        Profiles ??= new();
        while (Profiles.Count < ProfileCount) Profiles.Add(Profile.CreateDefault("Perfil " + (Profiles.Count + 1)));
        if (Profiles.Count > ProfileCount) Profiles.RemoveRange(ProfileCount, Profiles.Count - ProfileCount);
        for (int i = 0; i < Profiles.Count; i++)
        {
            Profiles[i] ??= Profile.CreateDefault("Perfil " + (i + 1));
            if (string.IsNullOrWhiteSpace(Profiles[i].Name)) Profiles[i].Name = "Perfil " + (i + 1);
            Profiles[i].Normalize();
        }
        ActiveProfile = Math.Clamp(ActiveProfile, 0, ProfileCount - 1);
        Triggers ??= new TriggerMap();
        if (!Enum.IsDefined(Theme)) Theme = AppTheme.System;
        if (!Enum.IsDefined(OverlayPosition)) OverlayPosition = OverlayPosition.BottomLeft;
        OverlayOpacity = Math.Clamp(OverlayOpacity, MinOverlayOpacity, 100);
        Haptics ??= new HapticsSettings();
        GameDetection ??= new GameDetectionSettings();
        WindowsPaddles ??= new WindowsPaddleSettings();
        WindowsPaddles.Normalize();
        if (SchemaVersion < CurrentSchema)
        {
            // 4.0.x had a single "vibração repassada" switch.
            if (SchemaVersion < 4) Haptics.Enabled = RumblePassthrough;
            SchemaVersion = CurrentSchema;
        }
        Haptics.Normalize();
        GameDetection.Normalize();
        RumblePassthrough = Haptics.Enabled;
    }
}

public enum AppTheme { System, Dark, Light }

/// <summary>Order shown in the window.</summary>
public enum PaddleAction { None, PlayPause, NextTrack, PreviousTrack, VolumeUp, VolumeDown, Mute, SwitchWindow, TaskView, ShowDesktop, Snip, GameBar }

public sealed class WindowsPaddleSettings
{
    public bool Enabled { get; set; } = true;
    public PaddleAction L4 { get; set; } = PaddleAction.PlayPause;
    public PaddleAction L5 { get; set; } = PaddleAction.NextTrack;
    public PaddleAction R4 { get; set; } = PaddleAction.VolumeUp;
    public PaddleAction R5 { get; set; } = PaddleAction.VolumeDown;

    /// <summary>The action of a back button, None for the others or when the option is off.</summary>
    public PaddleAction For(BackButton b) => !Enabled ? PaddleAction.None : b switch
    { BackButton.L4 => L4, BackButton.L5 => L5, BackButton.R4 => R4, BackButton.R5 => R5, _ => PaddleAction.None };

    public void Set(BackButton b, PaddleAction a)
    { if (b == BackButton.L4) L4 = a; else if (b == BackButton.L5) L5 = a; else if (b == BackButton.R4) R4 = a; else if (b == BackButton.R5) R5 = a; }

    public void Normalize()
    {
        static PaddleAction Known(PaddleAction a) => Enum.IsDefined(a) ? a : PaddleAction.None;
        L4 = Known(L4); L5 = Known(L5); R4 = Known(R4); R5 = Known(R5);
    }
}

/// <summary>Where the panel over the game shows up. The order is the one shown in the window.</summary>
public enum OverlayPosition { TopRight, TopLeft, BottomRight, BottomLeft, TopCenter }

/// <summary>Impulse triggers: the virtual Xbox 360 has no trigger motors, so their vibration is derived from the game's.</summary>
public enum TriggerRumbleMode { Off, Auto, Always }

/// <summary>Which Windows API drives the real controller's motors (Auto picks the first that sees it).</summary>
public enum HapticsApi { Auto, GameInput, WindowsGamingInput, XInput }

public sealed class HapticsSettings
{
    public const int MaxIntensity = 150;
    public bool Enabled { get; set; } = true;
    /// <summary>0–150 %, applied to every motor.</summary>
    public int Intensity { get; set; } = 100;
    public TriggerRumbleMode TriggerMode { get; set; } = TriggerRumbleMode.Auto;
    /// <summary>0–150 %, on top of <see cref="Intensity"/>, for the trigger motors.</summary>
    public int TriggerIntensity { get; set; } = 100;
    /// <summary>Short pulse when a macro starts or the Shift layer engages.</summary>
    public bool PulseOnMacro { get; set; }
    public HapticsApi Api { get; set; } = HapticsApi.Auto;

    public void Normalize()
    {
        Intensity = Math.Clamp(Intensity, 0, MaxIntensity);
        TriggerIntensity = Math.Clamp(TriggerIntensity, 0, MaxIntensity);
        if (!Enum.IsDefined(TriggerMode)) TriggerMode = TriggerRumbleMode.Auto;
        if (!Enum.IsDefined(Api)) Api = HapticsApi.Auto;
    }
}

public sealed class GameDetectionSettings
{
    /// <summary>On: macros run and the Nexus keys are taken only while a game is in front; elsewhere the keys type normally.</summary>
    public bool OnlyInGames { get; set; } = true;
    /// <summary>Executables always treated as games (e.g. "emulador.exe").</summary>
    public List<string> Always { get; set; } = new();
    /// <summary>Executables never treated as games (wins over everything else).</summary>
    public List<string> Never { get; set; } = new();
    /// <summary>Windows notification when a game is recognised.</summary>
    public bool Notify { get; set; }

    public void Normalize()
    {
        static List<string> Clean(List<string>? l) => (l ?? new()).Where(g => !string.IsNullOrWhiteSpace(g)).Select(Profile.NormalizeGame).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        Never = Clean(Never);
        Always = Clean(Always).Where(g => !Never.Contains(g, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>Puts <paramref name="exe"/> in one list (or none, for null = automatic).</summary>
    public void SetRule(string exe, bool? isGame)
    {
        var name = Profile.NormalizeGame(exe);
        Always.RemoveAll(g => g.Equals(name, StringComparison.OrdinalIgnoreCase));
        Never.RemoveAll(g => g.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (isGame == true) Always.Add(name);
        else if (isGame == false) Never.Add(name);
    }

    /// <summary>true = always a game, false = never, null = automatic.</summary>
    public bool? RuleFor(string? exe)
    {
        if (string.IsNullOrWhiteSpace(exe)) return null;
        var name = Profile.NormalizeGame(exe);
        if (Never.Contains(name, StringComparer.OrdinalIgnoreCase)) return false;
        if (Always.Contains(name, StringComparer.OrdinalIgnoreCase)) return true;
        return null;
    }
}
