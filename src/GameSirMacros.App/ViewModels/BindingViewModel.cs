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
            if (Steps.Count == 0) return "Vazio";
            return Model.Macro.Mode switch
            {
                MacroMode.Turbo => $"Turbo · {Model.Macro.TurboRate}/s",
                MacroMode.WhileHeld => $"Segurar · {Steps.Count} passos",
                MacroMode.Toggle => $"Liga/desliga · {Steps.Count} passos",
                _ => $"Uma vez · {Steps.Count} passos",
            };
        }
    }

    public string TotalText => $"{Steps.Count} passos · {Model.Macro.TotalDurationMs} ms";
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

    void Reindex() { for (int i = 0; i < Steps.Count; i++) Steps[i].Index = i + 1; }

    void OnStepChanged() => Changed();

    void Changed()
    {
        OnPropertyChanged(nameof(Enabled));
        OnPropertyChanged(nameof(Name));
        OnPropertyChanged(nameof(Mode));
        OnPropertyChanged(nameof(TurboRate));
        OnPropertyChanged(nameof(RepeatDelayMs));
        OnPropertyChanged(nameof(DisplayName));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(TotalText));
        OnPropertyChanged(nameof(IsEmpty));
        changed();
    }
}
