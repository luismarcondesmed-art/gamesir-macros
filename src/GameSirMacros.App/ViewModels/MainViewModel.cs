using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameSirMacros.App.Services;
using GameSirMacros.Core.Abstractions;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Nexus;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.ViewModels;

public sealed partial class ProfileTabViewModel(int index, string name) : ObservableObject
{
    public int Index { get; } = index;
    [ObservableProperty] string name = name;
    [ObservableProperty] bool isActive;
}

public sealed partial class MainViewModel : ObservableObject
{
    readonly MacroRuntime runtime;
    readonly Dispatcher ui;
    readonly ILogger<MainViewModel> log;
    readonly AppServices services;

    public MainViewModel(MacroRuntime runtime, AppServices services, NexusAssets nexus, ILogger<MainViewModel> log)
    {
        this.runtime = runtime;
        this.services = services;
        this.log = log;
        ui = Application.Current.Dispatcher;
        Monitor = new InputMonitorViewModel(runtime);
        Art = nexus.Resolve();
        FrontImage = LoadImage(Art.Front);
        PaddleLeftImage = LoadImage(Art.PaddleLeft);
        PaddleRightImage = LoadImage(Art.PaddleRight);
        ModelLabel = (Art.ProductType == "G7Pro" ? "G7 Pro" : Art.ProductType) + " · " + ColorName(Art.Color);

        var s = runtime.Settings;
        for (int i = 0; i < s.Profiles.Count; i++) Profiles.Add(new ProfileTabViewModel(i, s.Profiles[i].Name));
        macrosEnabled = s.MacrosEnabled;
        startWithWindows = s.StartWithWindows;
        rumblePassthrough = s.RumblePassthrough;
        recordTriggersFull = s.RecordTriggersFull;
        LoadProfile(s.ActiveProfile);

        runtime.Engine.TriggerChanged += (_, e) => Post(() => { var b = Find(e.Button); if (b is not null) b.IsPressed = e.Down; });
        runtime.Engine.MacroStateChanged += (_, e) => Post(() =>
        {
            if (e.Button is BackButton bb && Find(bb) is { } b) b.IsRunning = e.Running;
            else if (e.Button is null) IsTesting = e.Running;
        });
        foreach (var b in new[] { PadButtons.A, PadButtons.B, PadButtons.X, PadButtons.Y, PadButtons.LeftShoulder, PadButtons.RightShoulder, PadButtons.LeftThumb, PadButtons.RightThumb,
                                   PadButtons.DPadUp, PadButtons.DPadDown, PadButtons.DPadLeft, PadButtons.DPadRight, PadButtons.Back, PadButtons.Start, PadButtons.Guide })
            PaletteButtons.Add(new PaletteItem(Names.Of(b), "Toque em " + Names.Of(b), StepViewModel.ButtonBrush(b), AddButtonCommand, b));
        var dim = StepViewModel.ButtonBrush(PadButtons.None);
        PaletteAxes.Add(new PaletteItem("LT", "Gatilho esquerdo", dim, AddTriggerCommand, PadAxis.LeftTrigger));
        PaletteAxes.Add(new PaletteItem("RT", "Gatilho direito", dim, AddTriggerCommand, PadAxis.RightTrigger));
        PaletteAxes.Add(new PaletteItem("L ↑", "Analógico esquerdo para cima", dim, AddStickCommand, "LeftY:+"));
        PaletteAxes.Add(new PaletteItem("L ↓", "Analógico esquerdo para baixo", dim, AddStickCommand, "LeftY:-"));
        PaletteAxes.Add(new PaletteItem("L ←", "Analógico esquerdo para a esquerda", dim, AddStickCommand, "LeftX:-"));
        PaletteAxes.Add(new PaletteItem("L →", "Analógico esquerdo para a direita", dim, AddStickCommand, "LeftX:+"));
        PaletteAxes.Add(new PaletteItem("R ↑", "Analógico direito para cima", dim, AddStickCommand, "RightY:+"));
        PaletteAxes.Add(new PaletteItem("R ↓", "Analógico direito para baixo", dim, AddStickCommand, "RightY:-"));
        PaletteAxes.Add(new PaletteItem("R ←", "Analógico direito para a esquerda", dim, AddStickCommand, "RightX:-"));
        PaletteAxes.Add(new PaletteItem("R →", "Analógico direito para a direita", dim, AddStickCommand, "RightX:+"));

        runtime.Physical.ConnectionChanged += (_, _) => Post(RefreshStatus);
        runtime.Virtual.StatusChanged += (_, _) => Post(RefreshStatus);
        stats = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        stats.Tick += (_, _) => UpdateLiveStats();
        RefreshStatus();
    }

    readonly DispatcherTimer stats;
    bool onScreen;

    /// <summary>Main window shown and not minimized: live views update; otherwise they pause (≈0% CPU in the tray).</summary>
    public void SetOnScreen(bool visible)
    {
        if (visible == onScreen) return;
        onScreen = visible;
        if (visible) { Monitor.Attach(); UpdateLiveStats(); RefreshStatus(); stats.Start(); }
        else { Monitor.Detach(); stats.Stop(); }
        log.LogDebug("Janela principal {State}", visible ? "visível: atualizações ao vivo ligadas" : "oculta: atualizações ao vivo pausadas");
    }

    void UpdateLiveStats()
    {
        var p = runtime.Physical;
        var parts = new System.Collections.Generic.List<string>();
        if (p.IsConnected) { parts.Add($"{p.Stats.PollHz:0} Hz"); if (p.Battery is { } bat) parts.Add(bat == "Com fio" ? "sem bateria (com fio)" : "bateria " + bat.ToLowerInvariant()); }
        if (runtime.Virtual.Status == VirtualPadStatus.Connected) parts.Add($"{runtime.Virtual.ReportsSent:N0} envios");
        var running = runtime.Engine.ActiveRuns();
        if (running.Count > 0) parts.Add("executando " + string.Join(", ", running.Select(r => $"{r.Who} {r.Step}/{r.StepCount}")));
        LiveStats = string.Join("  ·  ", parts);
    }

    public ObservableCollection<ProfileTabViewModel> Profiles { get; } = new();
    public ObservableCollection<BindingViewModel> Bindings { get; } = new();
    public ObservableCollection<PaletteItem> PaletteButtons { get; } = new();
    public ObservableCollection<PaletteItem> PaletteAxes { get; } = new();

    [ObservableProperty] BindingViewModel? selected;
    [ObservableProperty] StepViewModel? selectedStep;
    [ObservableProperty] int activeProfile;
    [ObservableProperty] bool macrosEnabled;
    [ObservableProperty] bool startWithWindows;
    [ObservableProperty] bool rumblePassthrough;
    [ObservableProperty] bool recordTriggersFull;
    [ObservableProperty] bool isRecording;
    [ObservableProperty] bool isTesting;
    [ObservableProperty] bool isSettingsOpen;
    [ObservableProperty] bool isPaletteOpen;
    [ObservableProperty] string controllerStatus = "";
    [ObservableProperty] bool controllerOk;
    [ObservableProperty] string virtualStatus = "";
    [ObservableProperty] bool virtualOk;
    [ObservableProperty] bool needsDriver;
    [ObservableProperty] string hidHideStatus = "";
    [ObservableProperty] string linkText = "";
    [ObservableProperty] string liveStats = "";

    public InputMonitorViewModel Monitor { get; }
    public ControllerArt Art { get; }
    public ImageSource? FrontImage { get; }
    public ImageSource? PaddleLeftImage { get; }
    public ImageSource? PaddleRightImage { get; }
    public bool HasArt => FrontImage is not null;
    public string ModelLabel { get; }
    public string ArtSource => HasArt ? "Arte do GameSir Nexus" : "Desenho do app";

    static string ColorName(string c) => c switch { "Black" => "frente vermelha", "White" => "branco", _ => c };

    ImageSource? LoadImage(string? path)
    {
        if (path is null) return null;
        try
        {
            var bmp = new BitmapImage();
            bmp.BeginInit();
            bmp.CacheOption = BitmapCacheOption.OnLoad;
            bmp.UriSource = new Uri(path);
            bmp.EndInit();
            bmp.Freeze();
            return bmp;
        }
        catch (Exception ex) { log.LogWarning(ex, "Falha ao carregar imagem {Path}", path); return null; }
    }

    public string Version => "v" + typeof(MainViewModel).Assembly.GetName().Version?.ToString(3);
    public BindingViewModel L4 => Bindings[0];
    public BindingViewModel L5 => Bindings[1];
    public BindingViewModel R4 => Bindings[2];
    public BindingViewModel R5 => Bindings[3];

    BindingViewModel? Find(BackButton b) => Bindings.FirstOrDefault(x => x.Button == b);
    void Post(Action a) => ui.BeginInvoke(a, DispatcherPriority.Background);

    void LoadProfile(int index)
    {
        var sel = Selected?.Button ?? BackButton.L4;
        var profile = runtime.Settings.Profiles[index];
        Bindings.Clear();
        foreach (var b in profile.Bindings)
            Bindings.Add(new BindingViewModel(b, runtime.ProfileEdited) { TriggerKey = Names.Key(runtime.Settings.Triggers[b.Button]) });
        foreach (var p in Profiles) p.IsActive = p.Index == index;
        activeProfile = index;
        OnPropertyChanged(nameof(ActiveProfile));
        OnPropertyChanged(nameof(L4)); OnPropertyChanged(nameof(L5)); OnPropertyChanged(nameof(R4)); OnPropertyChanged(nameof(R5));
        Select(Find(sel));
    }

    partial void OnActiveProfileChanged(int value)
    {
        if (IsRecording) StopRecording();
        runtime.SetActiveProfile(value);
        LoadProfile(value);
    }

    partial void OnMacrosEnabledChanged(bool value) => runtime.SetMacrosEnabled(value);
    partial void OnStartWithWindowsChanged(bool value)
    {
        try { runtime.SetAutostart(value); }
        catch (Exception ex) { log.LogError(ex, "Falha ao configurar início com o Windows"); }
    }
    partial void OnRumblePassthroughChanged(bool value) { runtime.Settings.RumblePassthrough = value; runtime.SaveSoon(); log.LogInformation("Vibração repassada: {On}", value); }
    partial void OnRecordTriggersFullChanged(bool value) { runtime.Settings.RecordTriggersFull = value; runtime.SaveSoon(); log.LogInformation("Gatilhos na gravação: {Mode}", value ? "sempre total" : "valor real"); }

    partial void OnSelectedStepChanged(StepViewModel? oldValue, StepViewModel? newValue)
    {
        if (oldValue is not null) oldValue.IsSelected = false;
        if (newValue is not null) newValue.IsSelected = true;
    }

    [RelayCommand]
    void Select(BindingViewModel? b)
    {
        if (b is null) return;
        if (IsRecording) StopRecording();
        foreach (var x in Bindings) x.IsSelected = x == b;
        Selected = b;
        SelectedStep = null;
        IsSettingsOpen = false;
    }

    [RelayCommand] void SelectProfile(ProfileTabViewModel p) => ActiveProfile = p.Index;

    // ---- steps ----
    void Insert(MacroStep step)
    {
        if (Selected is null) return;
        var vm = new StepViewModel(step, runtime.ProfileEdited);
        int at = SelectedStep is null ? Selected.Steps.Count : Selected.Steps.IndexOf(SelectedStep) + 1;
        Selected.Steps.Insert(at, vm);
        SelectedStep = vm;
        IsPaletteOpen = false;
        log.LogInformation("{B}: passo adicionado ({Step})", Selected.Label, Names.Describe(step));
    }

    [RelayCommand] void AddButton(PadButtons b) => Insert(MacroStep.Tap(b, 60));
    [RelayCommand] void AddWait() => Insert(MacroStep.Wait(100));
    [RelayCommand] void AddTrigger(PadAxis a) => Insert(MacroStep.Move(a, 255, 60));
    [RelayCommand]
    void AddStick(string spec)
    {
        // spec: "LeftY:+" etc.
        var parts = spec.Split(':');
        var axis = Enum.Parse<PadAxis>(parts[0]);
        Insert(MacroStep.Move(axis, parts[1] == "+" ? short.MaxValue : short.MinValue, 200));
    }

    [RelayCommand] void TogglePalette() => IsPaletteOpen = !IsPaletteOpen;

    [RelayCommand]
    void RemoveStep(StepViewModel? s)
    {
        s ??= SelectedStep;
        if (Selected is null || s is null) return;
        int i = Selected.Steps.IndexOf(s);
        Selected.Steps.Remove(s);
        SelectedStep = Selected.Steps.Count == 0 ? null : Selected.Steps[Math.Clamp(i, 0, Selected.Steps.Count - 1)];
    }

    [RelayCommand]
    void DuplicateStep(StepViewModel? s)
    {
        s ??= SelectedStep;
        if (Selected is null || s is null) return;
        SelectedStep = s;
        Insert(s.Model.Clone());
    }

    public void MoveStep(StepViewModel s, int newIndex)
    {
        if (Selected is null) return;
        int old = Selected.Steps.IndexOf(s);
        newIndex = Math.Clamp(newIndex, 0, Selected.Steps.Count - 1);
        if (old < 0 || old == newIndex) return;
        Selected.Steps.Move(old, newIndex);
        SelectedStep = s;
    }

    [RelayCommand]
    async System.Threading.Tasks.Task ClearSteps()
    {
        if (Selected is null || Selected.Steps.Count == 0) return;
        if (!await services.ConfirmAsync("Limpar sequência?", $"Remove os {Selected.Steps.Count} passos de {Selected.Label}.", "Limpar")) return;
        Selected.ReplaceSteps(Array.Empty<MacroStep>());
        SelectedStep = null;
    }

    [RelayCommand]
    void Test()
    {
        if (Selected is null || Selected.Steps.Count == 0) return;
        if (!VirtualOk) { services.Toast("Controle virtual indisponível", "Instale o ViGEmBus pela configuração guiada."); return; }
        log.LogInformation("Teste de \"{Name}\" pelo editor", Selected.Name);
        runtime.Engine.Test(Selected.Model.Macro);
    }

    // ---- recording ----
    [RelayCommand]
    void ToggleRecording()
    {
        if (IsRecording) { StopRecording(); return; }
        if (Selected is null) return;
        if (!runtime.Physical.IsConnected) { services.Toast("Controle não encontrado", "Conecte o G7 Pro para gravar."); return; }
        runtime.StartRecording();
        IsRecording = true;
    }

    void StopRecording()
    {
        var steps = runtime.StopRecording();
        IsRecording = false;
        if (Selected is null) return;
        if (steps.Count == 0) { services.Toast("Nada gravado", "Nenhum botão foi pressionado."); return; }
        Selected.ReplaceSteps(steps);
        SelectedStep = null;
    }

    // ---- shell ----
    [RelayCommand] void ToggleSettings() => IsSettingsOpen = !IsSettingsOpen;
    [RelayCommand] void OpenLogs() => services.ShowLogs();
    [RelayCommand] void OpenStatus() => services.ShowStatus();
    [RelayCommand] void SelectIndex(string index) { if (int.TryParse(index, out var i) && i >= 0 && i < Bindings.Count) Select(Bindings[i]); }
    [RelayCommand] void ToggleMacros() => MacrosEnabled = !MacrosEnabled;
    [RelayCommand] void CloseOverlays() { IsSettingsOpen = false; IsPaletteOpen = false; }
    [RelayCommand] void OpenSetup() => services.ShowSetup();
    [RelayCommand] void OpenNexus() => services.Shell.OpenNexus();
    [RelayCommand] void OpenLogFolder() => services.Shell.OpenFolder(LogSetup.Folder);
    [RelayCommand] void ExportDiagnostics() => services.ExportDiagnostics();
    [RelayCommand] void ReconnectVirtual() { runtime.ConnectVirtual(); RefreshStatus(); }

    [RelayCommand]
    async System.Threading.Tasks.Task HidePhysical()
    {
        try
        {
            var ok = await services.Cloak.HideAsync();
            services.Toast(ok ? "Controle físico oculto dos jogos" : "HidHide não confirmou", ok ? "Enquanto o app estiver ativo, os jogos veem só o controle virtual. Ao sair ou pausar, o controle volta a aparecer." : "Veja os logs.");
        }
        catch (Exception ex) { log.LogError(ex, "Falha ao ocultar controle"); services.Toast("Não foi possível ocultar", ex.Message); }
        RefreshStatus();
    }

    [RelayCommand]
    async System.Threading.Tasks.Task UnhidePhysical()
    {
        try
        {
            var ok = await services.Cloak.UnhideAsync();
            services.Toast(ok ? "Controle físico visível novamente" : "HidHide não confirmou", "");
        }
        catch (Exception ex) { log.LogError(ex, "Falha ao mostrar controle"); services.Toast("Não foi possível desfazer", ex.Message); }
    }

    public void RefreshStatus()
    {
        var p = runtime.Physical;
        ControllerOk = p.IsConnected;
        ControllerStatus = p.IsConnected ? "G7 Pro conectado" : "Controle desconectado";
        var v = runtime.Virtual;
        VirtualOk = v.Status == VirtualPadStatus.Connected;
        NeedsDriver = v.Status == VirtualPadStatus.NotInstalled;
        VirtualStatus = v.Status switch
        {
            VirtualPadStatus.Connected => "Controle virtual ativo",
            VirtualPadStatus.NotInstalled => "ViGEmBus não instalado",
            VirtualPadStatus.Connecting => "Conectando…",
            VirtualPadStatus.Error => "Controle virtual com erro",
            _ => "Controle virtual desligado",
        };
        HidHideStatus = services.HidHide.CliPath is null ? "HidHide não instalado" : "HidHide instalado";
        try { var link = GameSirMacros.Infrastructure.Input.ControllerProbe.Read(); LinkText = p.IsConnected ? link.Connection : ""; }
        catch (Exception ex) { log.LogDebug(ex, "Falha ao consultar dispositivos"); }
    }

    public void ReloadAfterSetup()
    {
        LoadProfile(ActiveProfile);
        runtime.ApplyTriggers();
        RefreshStatus();
    }
}
