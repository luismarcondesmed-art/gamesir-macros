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

    public ButtonBinding this[BackButton b] => Bindings.First(x => x.Button == b);

    public static Profile CreateDefault(string name) => new()
    {
        Name = name,
        Bindings = Enum.GetValues<BackButton>().Select(b => new ButtonBinding
        {
            Button = b,
            Enabled = false,
            Macro = new Macro { Name = "Macro " + b },
        }).ToList(),
    };

    /// <summary>Repairs a profile loaded from disk (missing bindings, nulls).</summary>
    public void Normalize()
    {
        Bindings ??= new();
        foreach (var b in Enum.GetValues<BackButton>())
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

    public int this[BackButton b]
    {
        get => b switch { BackButton.L4 => L4, BackButton.L5 => L5, BackButton.R4 => R4, _ => R5 };
        set { switch (b) { case BackButton.L4: L4 = value; break; case BackButton.L5: L5 = value; break; case BackButton.R4: R4 = value; break; default: R5 = value; break; } }
    }

    public BackButton? Resolve(int vk)
    {
        foreach (var b in Enum.GetValues<BackButton>()) if (this[b] == vk) return b;
        return null;
    }

    public TriggerMap Clone() => (TriggerMap)MemberwiseClone();
}

public sealed class AppSettings
{
    public const int ProfileCount = 4;

    public int SchemaVersion { get; set; } = 2;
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
    }
}
