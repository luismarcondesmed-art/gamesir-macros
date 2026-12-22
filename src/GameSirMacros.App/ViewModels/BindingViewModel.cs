using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.ViewModels;

/// <summary>One back button (L4/L5/R4/R5) of the active profile and its macro.</summary>
public sealed partial class BindingViewModel : ObservableObject
{
    readonly Action changed;
    bool rebuilding;

    public BindingViewModel(ButtonBinding model, Action changed)
    {
        Model = model;
        this.changed = changed;
        Steps = new ObservableCollection<StepViewModel>(model.Macro.Steps.Select(s => new StepViewModel(s, OnStepChanged)));
        Reindex();
        Steps.CollectionChanged += OnStepsChanged;
    }

    public ButtonBinding Model { get; }
    public BackButton Button => Model.Button;
    public string Label => Model.Button.ToString();
    public ObservableCollection<StepViewModel> Steps { get; }

    [ObservableProperty] bool isSelected;
    [ObservableProperty] bool isPressed;
    [ObservableProperty] bool isRunning;
    [ObservableProperty] string triggerKey = "";

    public bool Enabled
    {
        get => Model.Enabled;
        set { if (Model.Enabled == value) return; Model.Enabled = value; Changed(); }
    }

    public string Name
    {
        get => Model.Macro.Name;
        set { value = (value ?? "").Trim(); if (value.Length > 40) value = value[..40]; if (Model.Macro.Name == value) return; Model.Macro.Name = value; Changed(); }
    }

    public MacroMode Mode
    {
        get => Model.Macro.Mode;
        set { if (Model.Macro.Mode == value) return; Model.Macro.Mode = value; Changed(); }
    }

    /// <summary>One chip of the "Remapear" panel; switching it on adds the control to the combo.</summary>
    public sealed partial class RemapChoice(BindingViewModel owner, RemapTarget value) : ObservableObject
    {
        public RemapTarget Value { get; } = value;
        public string Name { get; } = Remap.Name(value);
        public bool IsOn
        {
            get => owner.Model.Macro.RemapTo.Contains(Value);
            set => owner.SetRemap(Value, value);
        }
        public void Refresh() => OnPropertyChanged(nameof(IsOn));
    }

    System.Collections.Generic.IReadOnlyList<RemapChoice>? remapChoices;
    public System.Collections.Generic.IReadOnlyList<RemapChoice> RemapChoices =>
        remapChoices ??= Enum.GetValues<RemapTarget>().Select(t => new RemapChoice(this, t)).ToList();

    /// <summary>"L4 = RT + ← + B"</summary>
    public string RemapSummary => $"{Model.Button} = {Model.Macro.RemapTo.Describe()}";

    void SetRemap(RemapTarget t, bool on)
    {
        var list = Model.Macro.RemapTo;
        if (on == list.Contains(t)) return;
        if (on) list.Add(t);
        else if (list.Count > 1) list.Remove(t); // at least one control
        foreach (var c in RemapChoices) c.Refresh();
        Changed();
    }

    public int TurboRate
    {
        get => Model.Macro.TurboRate;
        set { value = Math.Clamp(value, 1, 30); if (Model.Macro.TurboRate == value) return; Model.Macro.TurboRate = value; Changed(); }
    }

    public int RepeatDelayMs
    {
        get => Model.Macro.RepeatDelayMs;
        set { value = Math.Clamp(value, 1, 2000); if (Model.Macro.RepeatDelayMs == value) return; Model.Macro.RepeatDelayMs = value; Changed(); }
    }

    public string DisplayName => string.IsNullOrWhiteSpace(Model.Macro.Name) ? "Sem nome" : Model.Macro.Name;

    public string Summary
    {
        get
        {
            if (!Model.Enabled) return "Desativado";
            if (Model.Macro.Mode == MacroMode.Remap) return $"= {Model.Macro.RemapTo.Describe()}";
            if (Steps.Count == 0) return "⚠ Macro vazia: não faz nada";
            return Model.Macro.Mode switch
            {
                MacroMode.Turbo => $"Turbo · {Model.Macro.TurboRate}/s",
                MacroMode.WhileHeld => $"Repetir · {StepCount}",
                MacroMode.Hold => $"Manter · {StepCount}",
                MacroMode.Toggle => $"Liga/desliga · {StepCount}",
                _ => $"Uma vez · {StepCount}",
            };
        }
    }

    string StepCount => Steps.Count == 1 ? "1 passo" : $"{Steps.Count} passos";
    public string TotalText => $"{StepCount} · {Model.Macro.TotalDurationMs} ms";
    public bool IsEmpty => Steps.Count == 0;

    public void ReplaceSteps(System.Collections.Generic.IEnumerable<MacroStep> steps)
    {
        rebuilding = true;
        Steps.Clear();
        foreach (var s in steps) Steps.Add(new StepViewModel(s, OnStepChanged));
        rebuilding = false;
        SyncModel();
    }

    void OnStepsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (rebuilding) return;
        SyncModel();
    }

    void SyncModel()
    {
        Model.Macro.Steps = Steps.Select(s => s.Model).ToList();
        Reindex();
        Changed();
    }

    void Reindex() { for (int i = 0; i < Steps.Count; i++) Steps[i].Index = i + 1; UpdateHeld(); }

    /// <summary>
    /// What the virtual pad is holding after each step, shown as chips under the step, so a
    /// sequence like RT + ← → solta ← → B reads at a glance.
    /// </summary>
    void UpdateHeld()
    {
        bool hold = Model.Macro.Mode == MacroMode.Hold;
        var held = new System.Collections.Generic.List<(string Key, string Label)>();
        void Set(string key, string? label)
        {
            int i = held.FindIndex(h => h.Key == key);
            if (label is null) { if (i >= 0) held.RemoveAt(i); return; }
            if (i >= 0) held[i] = (key, label); else held.Add((key, label));
        }
        foreach (var s in Steps)
        {
            var m = s.Model;
            switch (m.Kind)
            {
                case StepKind.Press: Set("b" + m.Button, Names.Of(m.Button)); break;
                case StepKind.Release: Set("b" + m.Button, null); break;
                case StepKind.Tap: if (hold && m.Button != PadButtons.None) Set("b" + m.Button, Names.Of(m.Button)); break;
                case StepKind.Axis:
                    if (hold || m.DurationMs <= 0)
                        Set("a" + m.Axis, m.Value == 0 ? null : PadState.IsTrigger(m.Axis) && m.Value >= 255 ? Names.Of(m.Axis) : $"{Names.Of(m.Axis)} {Names.Percent(m)}");
                    break;
            }
            s.Held = held.Select(h => h.Label).ToList();
        }
    }

    void OnStepChanged() => Changed();

    void Changed()
    {
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(RemapSummary));
        UpdateHeld();
        OnPropertyChanged(nameof(TurboRate));
        OnPropertyChanged(nameof(RepeatDelayMs));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(IsEmpty));
        changed();
    }
}
