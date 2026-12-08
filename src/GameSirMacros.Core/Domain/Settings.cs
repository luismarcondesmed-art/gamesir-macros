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

    public int SchemaVersion { get; set; } = 3;
    public bool MacrosEnabled { get; set; } = true;
    public int ActiveProfile { get; set; }
    public List<Profile> Profiles { get; set; } = new();
    public TriggerMap Triggers { get; set; } = new();
    public bool SetupCompleted { get; set; }
    public bool StartWithWindows { get; set; }
    public bool RumblePassthrough { get; set; } = true;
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
    /// <summary>Main screen shows the controller in 3D (falls back to 2D on PCs without 3D acceleration).</summary>
    public bool Controller3D { get; set; } = true;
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
    }
}

public enum AppTheme { System, Dark, Light }
