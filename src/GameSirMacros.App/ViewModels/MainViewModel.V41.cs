// Backing fields are set directly on purpose where a load must not trigger the save in On…Changed.
#pragma warning disable MVVMTK0034
using System;
using System.Collections.ObjectModel;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameSirMacros.Core.Domain;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.ViewModels;

/// <summary>4.1: vibration (grips + triggers) and game detection.</summary>
public sealed partial class MainViewModel
{
    public static readonly string[] TriggerModeChoices = { "Desligada", "Automática", "Sempre" };
    public static readonly string[] HapticsApiChoices = { "Automático", "GameInput", "Windows.Gaming.Input", "XInput (sem gatilhos)" };
    public string[] TriggerModes => TriggerModeChoices;
    public string[] HapticsApis => HapticsApiChoices;

    // ---- vibration ----
    [ObservableProperty] bool hapticsEnabled;
    [ObservableProperty] int hapticsIntensity;
    [ObservableProperty] int triggerModeIndex;
    [ObservableProperty] int triggerIntensity;
    [ObservableProperty] bool pulseOnMacro;
    [ObservableProperty] int hapticsApiIndex;
    /// <summary>"Via GameInput · VID 3537 PID 6701 · 4 motores".</summary>
    [ObservableProperty] string hapticsInfo = "";
    [ObservableProperty] bool triggersAvailable = true;

    // ---- games ----
    [ObservableProperty] bool onlyInGames;
    [ObservableProperty] bool gameNotify;
    [ObservableProperty] bool gameActive;
    /// <summary>Status-bar chip: "Jogo detectado: ELDEN RING" / "Nenhum jogo · macros em espera".</summary>
    [ObservableProperty] string gameStatusText = "";
    [ObservableProperty] string gameDetailText = "";
    [ObservableProperty] string? candidateExe;
    [ObservableProperty] string candidateText = "";
    public ObservableCollection<string> AlwaysGames { get; } = new();
    public ObservableCollection<string> NeverGames { get; } = new();
    public bool HasCandidate => CandidateExe is not null;
    partial void OnCandidateExeChanged(string? value) => OnPropertyChanged(nameof(HasCandidate));

    void InitV41()
    {
        var s = runtime.Settings;
        hapticsEnabled = s.Haptics.Enabled;
        hapticsIntensity = s.Haptics.Intensity;
        triggerModeIndex = (int)s.Haptics.TriggerMode;
        triggerIntensity = s.Haptics.TriggerIntensity;
        pulseOnMacro = s.Haptics.PulseOnMacro;
        hapticsApiIndex = (int)s.Haptics.Api;
        onlyInGames = s.GameDetection.OnlyInGames;
        gameNotify = s.GameDetection.Notify;
        SyncGameLists();
    }

    /// <summary>The agent (tray) changed game options or rules.</summary>
    void SyncV41()
    {
        OnlyInGames = runtime.Settings.GameDetection.OnlyInGames;
        SyncGameLists();
    }

    void SyncGameLists()
    {
        Fill(AlwaysGames, runtime.Settings.GameDetection.Always);
        Fill(NeverGames, runtime.Settings.GameDetection.Never);
        static void Fill(ObservableCollection<string> target, System.Collections.Generic.List<string> source)
        {
            target.Clear();
            foreach (var g in source) target.Add(g);
        }
    }

    /// <summary>Once a second while the window is on screen.</summary>
    void RefreshV41Live()
    {
        var snap = runtime.Snap;
        bool linked = runtime.AgentConnected;
        GameActive = linked && snap.GameActive;
        GameStatusText = !linked ? "" : snap.GameActive ? (snap.GameTesting ? "Modo de teste · janela do app" : "Jogo detectado: " + snap.GameName)
            : OnlyInGames ? "Nenhum jogo · macros em espera" : "";
        GameDetailText = !linked ? "Agente em segundo plano não conectado."
            : snap.GameActive ? $"{snap.GameName} ({snap.GameExe}) — {snap.GameReason}"
            : OnlyInGames ? "Nenhum jogo em primeiro plano: as teclas do Nexus funcionam normalmente no Windows e as macros esperam."
            : "Macros sempre ativas (detecção de jogos desligada).";
        CandidateExe = snap.CandidateExe;
        CandidateText = snap.CandidateExe is null ? "" : $"{snap.CandidateExe} · {snap.CandidateVerdict}";
        HapticsInfo = !linked ? "" : snap.HapticsApi is null ? "Nenhuma API alcança o controle agora (" + snap.HapticsText + ")" : "Via " + snap.HapticsText;
        TriggersAvailable = !linked || snap.HapticsApi is null || snap.HapticsTriggers;
    }

    void SaveHaptics(string what, object value)
    {
        runtime.SaveSoon();
        log.LogInformation("Vibração: {What} = {Value}", what, value);
    }

    partial void OnHapticsEnabledChanged(bool value) { runtime.Settings.Haptics.Enabled = value; runtime.Settings.RumblePassthrough = value; SaveHaptics("ligada", value); }
    partial void OnHapticsIntensityChanged(int value) { runtime.Settings.Haptics.Intensity = Math.Clamp(value, 0, HapticsSettings.MaxIntensity); SaveHaptics("intensidade", value + "%"); }
    partial void OnTriggerModeIndexChanged(int value) { runtime.Settings.Haptics.TriggerMode = (TriggerRumbleMode)Math.Clamp(value, 0, 2); SaveHaptics("gatilhos", runtime.Settings.Haptics.TriggerMode); }
    partial void OnTriggerIntensityChanged(int value) { runtime.Settings.Haptics.TriggerIntensity = Math.Clamp(value, 0, HapticsSettings.MaxIntensity); SaveHaptics("intensidade nos gatilhos", value + "%"); }
    partial void OnPulseOnMacroChanged(bool value) { runtime.Settings.Haptics.PulseOnMacro = value; SaveHaptics("pulso ao iniciar macro", value); }
    partial void OnHapticsApiIndexChanged(int value) { runtime.Settings.Haptics.Api = (HapticsApi)Math.Clamp(value, 0, 3); SaveHaptics("método", runtime.Settings.Haptics.Api); }
    partial void OnOnlyInGamesChanged(bool value)
    {
        if (runtime.Settings.GameDetection.OnlyInGames == value) return; // echo of a tray change
        runtime.Settings.GameDetection.OnlyInGames = value; runtime.SaveSoon();
        log.LogInformation("Macros só em jogos: {On}", value);
    }
    partial void OnGameNotifyChanged(bool value) { runtime.Settings.GameDetection.Notify = value; runtime.SaveSoon(); }

    [RelayCommand] Task TestGrips() => TestHaptics(false);
    [RelayCommand] Task TestTriggers() => TestHaptics(true);

    async Task TestHaptics(bool triggers)
    {
        runtime.SaveNow(); // test with what is on screen now
        var r = await runtime.TestHapticsAsync(triggers);
        if (r is null) { services.Toast("Sem resposta do agente", "O app em segundo plano não respondeu."); return; }
        if (r.Api is null) services.Toast("O controle não recebeu a vibração", "Nenhuma API do Windows alcança o controle agora. Ele está ligado?");
        else if (triggers && !r.Triggers) services.Toast("Gatilhos sem vibração neste modo", $"Vibrando pelos grips via {r.Api}: esta API não aciona os motores dos gatilhos. Tente outro método em Avançado.");
        else services.Toast(triggers ? "Testando gatilhos" : "Testando vibração", "Via " + r.Detail);
    }

    [RelayCommand] void MarkCandidateGame() { if (CandidateExe is { } e) SetRule(e, true); }
    [RelayCommand] void MarkCandidateNotGame() { if (CandidateExe is { } e) SetRule(e, false); }
    [RelayCommand] void ClearGameRule(string exe) => SetRule(exe, null);

    void SetRule(string exe, bool? isGame)
    {
        runtime.SetGameRule(exe, isGame);
        runtime.Settings.GameDetection.SetRule(exe, isGame); // the agent echoes it back; show it at once
        SyncGameLists();
        services.Toast(isGame switch { true => "Sempre será tratado como jogo", false => "Nunca será tratado como jogo", _ => "Detecção automática" }, exe);
    }
}
