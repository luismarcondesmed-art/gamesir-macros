using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameSirMacros.App.Services;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Drivers;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.ViewModels;

public enum SetupStepState { Pending, Current, Done, Skipped }

public sealed partial class SetupStepItem(int index, string title, string icon) : ObservableObject
{
    public int Index { get; } = index;
    public string Title { get; } = title;
    public string Icon { get; } = icon;
    public int Number => Index + 1;
    [ObservableProperty] SetupStepState state;
}

public enum MapState { Waiting, Listening, Done, Error }

public sealed partial class MapItem(BackButton button) : ObservableObject
{
    public BackButton Button { get; } = button;
    public string Label => Button.ToString();
    [ObservableProperty] string key = "—";
    [ObservableProperty] MapState state;
}

public sealed partial class SetupViewModel : ObservableObject, IDisposable
{
    public const int LastStep = 4;
    readonly MacroRuntime runtime;
    readonly DriverManager drivers;
    readonly HidHideService hidHide;
    readonly AppServices services;
    readonly ILogger<SetupViewModel> log;
    readonly DispatcherTimer poll;
    CancellationTokenSource? captureCts;

    public SetupViewModel(MacroRuntime runtime, DriverManager drivers, HidHideService hidHide, AppServices services, ILogger<SetupViewModel> log)
    {
        this.runtime = runtime; this.drivers = drivers; this.hidHide = hidHide; this.services = services; this.log = log;
        Steps.Add(new SetupStepItem(0, "Controle", "XboxController24"));
        Steps.Add(new SetupStepItem(1, "Controle virtual", "PlugConnected24"));
        Steps.Add(new SetupStepItem(2, "Botões traseiros", "Keyboard24"));
        Steps.Add(new SetupStepItem(3, "Ocultar dos jogos", "EyeOff24"));
        Steps.Add(new SetupStepItem(4, "Pronto", "CheckmarkCircle24"));
        foreach (var b in BackButtons.Paddles)
            MapItems.Add(new MapItem(b) { Key = Names.Key(runtime.Settings.Triggers[b]), State = runtime.Settings.SetupCompleted ? MapState.Done : MapState.Waiting });

        log.LogInformation("Configuração guiada aberta");
        poll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        poll.Tick += (_, _) => Refresh();
        poll.Start();
        Refresh();
        UpdateSteps();
        // Quick check: what is already fine is checked off at once; the wizard opens on the first thing to fix
        // (the "Pronto" summary when everything is fine), so a working PC takes seconds.
        var first = Enumerable.Range(0, LastStep).FirstOrDefault(IsSkipped, LastStep);
        if (first > 0)
        {
            log.LogInformation("Verificação rápida: {N} passo(s) já ok", first);
            CurrentStep = first;
        }
    }

    public ObservableCollection<SetupStepItem> Steps { get; } = new();
    public ObservableCollection<MapItem> MapItems { get; } = new();

    [ObservableProperty] int currentStep;
    [ObservableProperty] bool showTip;

    // step 0
    [ObservableProperty] bool controllerConnected;
    // step 1
    [ObservableProperty] bool driverInstalled;
    [ObservableProperty] bool virtualOk;
    [ObservableProperty] bool isBusy;
    [ObservableProperty] double progress;
    [ObservableProperty] bool progressKnown;
    [ObservableProperty] string busyText = "";
    [ObservableProperty] string error = "";
    [ObservableProperty] bool rebootNeeded;
    // step 2
    [ObservableProperty] bool isCapturing;
    [ObservableProperty] string captureHint = "";
    // step 3
    [ObservableProperty] bool hidHideInstalled;
    [ObservableProperty] bool hidden;

    public event EventHandler? Finished;

    public bool AllMapped => MapItems.All(m => m.State == MapState.Done);
    public string PrimaryText => CurrentStep switch { LastStep => "Concluir", 3 => Hidden || !HidHideInstalled ? "Continuar" : "Pular", _ => "Continuar" };

    partial void OnCurrentStepChanged(int value)
    {
        ShowTip = false;
        Error = "";
        UpdateSteps();
        OnPropertyChanged(nameof(PrimaryText));
        log.LogInformation("Configuração guiada: passo {Step} ({Title})", value + 1, Steps[value].Title);
        if (value == 2 && !AllMapped) _ = CaptureAllAsync();
        if (value != 2) captureCts?.Cancel();
    }

    void UpdateSteps()
    {
        foreach (var s in Steps)
            s.State = s.Index == CurrentStep ? SetupStepState.Current
                : s.Index < CurrentStep ? (IsSkipped(s.Index) ? SetupStepState.Skipped : SetupStepState.Done)
                : SetupStepState.Pending;
    }

    bool IsSkipped(int i) => i switch { 0 => !ControllerConnected, 1 => !VirtualOk, 2 => !AllMapped, 3 => !Hidden, _ => false };

    void Refresh()
    {
        ControllerConnected = runtime.Physical.IsConnected;
        VirtualOk = runtime.Virtual.Status == VirtualPadStatus.Connected;
        DriverInstalled = VirtualOk || runtime.Virtual.Status != VirtualPadStatus.NotInstalled;
        HidHideInstalled = hidHide.CliPath is not null;
        Hidden = HidHideInstalled; // hiding itself is automatic (helper service)
        OnPropertyChanged(nameof(PrimaryText));
    }

    [RelayCommand] void Back() { if (CurrentStep > 0) CurrentStep--; }

    [RelayCommand]
    void Next()
    {
        if (IsBusy) return;
        if (CurrentStep < LastStep) { CurrentStep++; return; }
        runtime.Settings.SetupCompleted = true;
        runtime.ApplyTriggers();
        runtime.SaveNow();
        log.LogInformation("Configuração guiada concluída (controle {C}, virtual {V}, botões {B}, oculto {H})", ControllerConnected, VirtualOk, AllMapped, Hidden);
        Finished?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand] void GoTo(SetupStepItem s) { if (!IsBusy) CurrentStep = s.Index; }
    [RelayCommand] void ToggleTip() => ShowTip = !ShowTip;
    [RelayCommand] void OpenNexus() => services.Shell.OpenNexus();

    // ---- step 1: ViGEmBus ----
    [RelayCommand]
    async Task InstallDriver()
    {
        if (!await services.ConfirmAsync("Instalar ViGEmBus?",
                "Baixa o instalador oficial da Nefarius (GitHub), confere a assinatura e pede permissão de administrador.", "Instalar")) return;
        await RunInstall(DriverKind.ViGEmBus);
        if (runtime.ConnectVirtual()) log.LogInformation("Controle virtual ativo após instalação");
        Refresh();
    }

    // ---- step 3: HidHide ----
    [RelayCommand]
    async Task InstallHidHide()
    {
        if (!await services.ConfirmAsync("Instalar HidHide?",
                "Baixa o instalador oficial da Nefarius (GitHub), confere a assinatura e pede permissão de administrador. Pode pedir reinício.", "Instalar")) return;
        await RunInstall(DriverKind.HidHide);
        Refresh();
    }

    async Task RunInstall(DriverKind kind)
    {
        Error = "";
        IsBusy = true; Progress = 0; ProgressKnown = false; BusyText = "Preparando…";
        var progress = new Progress<InstallProgress>(p =>
        {
            BusyText = p.Stage;
            ProgressKnown = p.Fraction is not null;
            if (p.Fraction is double f) Progress = f * 100;
        });
        try
        {
            RebootNeeded = await drivers.InstallAsync(kind, progress, CancellationToken.None) || RebootNeeded;
        }
        catch (Exception ex)
        {
            Error = ex is DriverInstallException ? ex.Message : "Falha na instalação: " + ex.Message;
            log.LogError(ex, "Instalação de {Kind} falhou", kind);
        }
        finally { IsBusy = false; }
    }

    // ---- step 2: back buttons ----
    [RelayCommand]
    async Task Remap()
    {
        foreach (var m in MapItems) { m.State = MapState.Waiting; }
        OnPropertyChanged(nameof(AllMapped));
        await CaptureAllAsync();
    }

    [RelayCommand] Task Retry() => CaptureAllAsync();

    async Task CaptureAllAsync()
    {
        if (IsCapturing) return;
        captureCts?.Cancel();
        captureCts = new CancellationTokenSource();
        var ct = captureCts.Token;
        IsCapturing = true;
        try
        {
            foreach (var m in MapItems)
            {
                if (m.State == MapState.Done) continue;
                while (!ct.IsCancellationRequested)
                {
                    m.State = MapState.Listening;
                    CaptureHint = $"Aperte {m.Label} no controle";
                    var vk = await runtime.Keys.CaptureNextKeyAsync(TimeSpan.FromSeconds(30), ct);
                    if (ct.IsCancellationRequested) { m.State = MapState.Waiting; return; }
                    if (vk is null)
                    {
                        m.State = MapState.Error;
                        CaptureHint = $"Nada recebido de {m.Label}. Confira o mapeamento no Nexus.";
                        log.LogWarning("Nenhuma tecla recebida para {B}", m.Button);
                        return;
                    }
                    var dup = MapItems.FirstOrDefault(x => x != m && x.State == MapState.Done && runtime.Settings.Triggers[x.Button] == vk.Value);
                    if (dup is not null)
                    {
                        m.State = MapState.Error;
                        CaptureHint = $"Essa tecla já é do {dup.Label}. Aperte {m.Label}.";
                        log.LogWarning("{B}: tecla {K} já usada por {D}", m.Button, Names.Key(vk.Value), dup.Button);
                        await Task.Delay(900, CancellationToken.None);
                        continue;
                    }
                    runtime.Settings.Triggers[m.Button] = vk.Value;
                    m.Key = Names.Key(vk.Value);
                    m.State = MapState.Done;
                    log.LogInformation("{B} → {K} (0x{Vk:X2})", m.Button, m.Key, vk.Value);
                    break;
                }
            }
            CaptureHint = "Tudo certo!";
            runtime.ApplyTriggers();
            runtime.SaveSoon();
        }
        finally
        {
            IsCapturing = false;
            OnPropertyChanged(nameof(AllMapped));
        }
    }

    public void Dispose()
    {
        poll.Stop();
        captureCts?.Cancel();
    }
}
