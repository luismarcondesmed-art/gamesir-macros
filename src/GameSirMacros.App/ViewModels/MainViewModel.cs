// Backing fields are set directly on purpose where a load must not trigger the save in On…Changed.
#pragma warning disable MVVMTK0034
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
using GameSirMacros.Infrastructure.Update;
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
    readonly UpdateService updates;
    readonly Uninstaller uninstaller;

    public MainViewModel(MacroRuntime runtime, AppServices services, NexusAssets nexus, UpdateService updates, Uninstaller uninstaller, ILogger<MainViewModel> log)
    {
        this.runtime = runtime;
        this.services = services;
        this.updates = updates;
        this.uninstaller = uninstaller;
        this.log = log;
        ui = Application.Current.Dispatcher;
        Monitor = new InputMonitorViewModel(runtime);
        Art = nexus.Resolve();
        // The controller is drawn by the app (sharp, theme-aware); the Nexus artwork is no longer decoded (saves memory).
        ModelLabel = (Art.ProductType == "G7Pro" ? "G7 Pro" : Art.ProductType) + " · " + ColorName(Art.Color);

        var s = runtime.Settings;
        for (int i = 0; i < s.Profiles.Count; i++) Profiles.Add(new ProfileTabViewModel(i, s.Profiles[i].Name));
        macrosEnabled = s.MacrosEnabled;
        startWithWindows = s.StartWithWindows;
        recordTriggersFull = s.RecordTriggersFull;
        checkUpdatesOnStartup = s.CheckUpdatesOnStartup;
        InitV3();
        InitV41();
        updateStatus = $"Versão instalada: {UpdateService.Current.ToString(3)}";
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
        runtime.LinkChanged += _ => Post(() => { StartWithWindows = runtime.Settings.StartWithWindows; RefreshStatus(); });
        runtime.ExternalStateChanged += () => Post(() =>
        {
            MacrosEnabled = runtime.Settings.MacrosEnabled;
            ActiveProfile = runtime.Settings.ActiveProfile;
            SyncTrayOptions();
        });
        runtime.RecordedFromController += (p, b, undone) => Post(() =>
        {
            if (p == ActiveProfile && !EditingShift) LoadProfile(p);
            if (undone) services.Toast($"Macro anterior de {b} de volta", "A última gravação foi desfeita.");
            else services.Toast($"Macro de {b} gravada pelo controle", "Já está salva no perfil.");
        });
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
        XboxMode = runtime.ControllerMode == "Xbox";
        RefreshV3Live();
        RefreshV41Live();
        var p = runtime.Physical;
        var parts = new System.Collections.Generic.List<string>();
        if (p.IsConnected) { parts.Add($"{p.Stats.PollHz:0} Hz"); if (runtime.Snap.BatteryPercent is int pct) parts.Add($"bateria {pct}%"); else if (p.Battery is { } bat) parts.Add(bat == "Com fio" ? "sem bateria (com fio)" : "bateria " + bat.ToLowerInvariant()); }
        if (runtime.Virtual.Status == VirtualPadStatus.Connected) parts.Add($"{runtime.Virtual.ReportsSent:N0} envios");
        var running = runtime.Engine.ActiveRuns();
        if (running.Count > 0) parts.Add("executando " + string.Join(", ", running.Select(r => $"{r.Who} {r.Step}/{r.StepCount}")));
        LiveStats = string.Join("  ·  ", parts);
        CloakText = "Estado: " + services.Cloak.Describe();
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
    [ObservableProperty] bool recordTriggersFull;
    [ObservableProperty] bool isRecording;
    [ObservableProperty] bool isTesting;
    [ObservableProperty] bool isSettingsOpen;
    [ObservableProperty] int settingsPage;
    [ObservableProperty] bool isPaletteOpen;
    [ObservableProperty] string controllerStatus = "";
    [ObservableProperty] bool controllerOk;
    [ObservableProperty] string virtualStatus = "";
    [ObservableProperty] bool virtualOk;
    [ObservableProperty] bool needsDriver;
    [ObservableProperty] string hidHideStatus = "";
    [ObservableProperty] bool controllerHidden;
    /// <summary>Controller switched to Xbox/GIP mode (GameSir Nexus was opened): back buttons cannot reach the app.</summary>
    [ObservableProperty] bool xboxMode;
    [ObservableProperty] string cloakText = "";
    [ObservableProperty] string linkText = "";
    [ObservableProperty] string liveStats = "";
    [ObservableProperty] bool checkUpdatesOnStartup;
    [ObservableProperty] string updateStatus = "";
    [ObservableProperty] string updateNotes = "";
    [ObservableProperty] bool isUpdateAvailable;
    [ObservableProperty] bool isUpdating;
    [ObservableProperty] double updateProgress;
    [ObservableProperty] bool uninstallDeleteData;
    [ObservableProperty] bool uninstallDrivers;
    UpdateInfo? available;

    public InputMonitorViewModel Monitor { get; }
    public ControllerArt Art { get; }
    public string ModelLabel { get; }
    public string ArtSource => "Desenho do app (vetorial)";

    static string ColorName(string c) => c switch { "Black" => "frente vermelha", "White" => "branco", _ => c };

    public string Version => "v" + typeof(MainViewModel).Assembly.GetName().Version?.ToString(3);
    public BindingViewModel L4 => Bindings[0];
    public BindingViewModel L5 => Bindings[1];
    public BindingViewModel R4 => Bindings[2];
    public BindingViewModel R5 => Bindings[3];
    /// <summary>Face-button slots: only in the Shift layer (null in the normal one).</summary>
    /// <summary>The Share button (read from the HID report).</summary>
    public BindingViewModel? ShareSlot => Find(BackButton.Share);
    public BindingViewModel? FaceA => Find(BackButton.A);
    public BindingViewModel? FaceB => Find(BackButton.B);
    public BindingViewModel? FaceX => Find(BackButton.X);
    public BindingViewModel? FaceY => Find(BackButton.Y);

    BindingViewModel? Find(BackButton b) => Bindings.FirstOrDefault(x => x.Button == b);
    void Post(Action a) => ui.BeginInvoke(a, DispatcherPriority.Background);

    void LoadProfile(int index)
    {
        var sel = Selected?.Button ?? BackButton.L4;
        var profile = runtime.Settings.Profiles[index];
        Bindings.Clear();
        foreach (var b in EditingShift ? profile.ShiftBindings : profile.Bindings)
            Bindings.Add(new BindingViewModel(b, runtime.ProfileEdited) { TriggerKey = b.Button.IsFace() ? $"Shift + {b.Button}" : b.Button == BackButton.Share ? "Share (captura)" : Names.Key(runtime.Settings.Triggers[b.Button]) });
        foreach (var p in Profiles) p.IsActive = p.Index == index;
        LoadProfileExtras(profile);
        activeProfile = index;
        OnPropertyChanged(nameof(ActiveProfile));
        OnPropertyChanged(nameof(L4)); OnPropertyChanged(nameof(L5)); OnPropertyChanged(nameof(R4)); OnPropertyChanged(nameof(R5));
        OnPropertyChanged(nameof(ShareSlot));
        OnPropertyChanged(nameof(FaceA)); OnPropertyChanged(nameof(FaceB)); OnPropertyChanged(nameof(FaceX)); OnPropertyChanged(nameof(FaceY));
        Select(Find(sel) ?? Bindings[0]);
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
    partial void OnRecordTriggersFullChanged(bool value) { runtime.Settings.RecordTriggersFull = value; runtime.SaveSoon(); log.LogInformation("Gatilhos na gravação: {Mode}", value ? "sempre total" : "valor real"); }
    partial void OnCheckUpdatesOnStartupChanged(bool value) { runtime.Settings.CheckUpdatesOnStartup = value; runtime.SaveSoon(); log.LogInformation("Verificar atualizações ao iniciar: {On}", value); }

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
    /// <summary>Opens a page of the Windows Settings app (ms-settings:PAGE).</summary>
    [RelayCommand] void OpenWindowsSettings(string page) => services.Shell.OpenWindowsSettings(page);
    [RelayCommand] void OpenLogFolder() => services.Shell.OpenFolder(LogSetup.Folder);
    [RelayCommand] void ExportDiagnostics() => services.ExportDiagnostics();
    [RelayCommand] void ReconnectVirtual() { runtime.ConnectVirtual(); RefreshStatus(); }

    public void RefreshStatus()
    {
        var p = runtime.Physical;
        ControllerOk = p.IsConnected;
        XboxMode = runtime.ControllerMode == "Xbox";
        RefreshV3Live();
        // Present in Windows but invisible to us: HidHide hides it from this exe (e.g. new install path).
        bool hidden = false;
        if (!p.IsConnected && services.HidHide.CliPath is not null)
        {
            try { hidden = services.HidHide.CountGamepads() > 0; } catch (Exception ex) { log.LogDebug(ex, "Falha ao contar gamepads"); }
        }
        if (hidden && !ControllerHidden) log.LogWarning("Controle GameSir presente no Windows, mas invisível para este app: oculto pelo HidHide (app não liberado neste caminho: {Path})", Environment.ProcessPath);
        ControllerHidden = hidden;
        ControllerStatus = !runtime.AgentConnected && !runtime.ReadOnly ? "Conectando ao agente em segundo plano…"
            : p.IsConnected ? "G7 Pro conectado" : runtime.ControllerMode == "Off" ? "Controle desligado · receptor pronto" : hidden ? "Controle oculto pelo HidHide" : "Controle desconectado";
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
        CloakText = "Estado: " + services.Cloak.Describe();
        try { var link = GameSirMacros.Infrastructure.Input.ControllerProbe.Read(); LinkText = p.IsConnected ? link.Connection : ""; }
        catch (Exception ex) { log.LogDebug(ex, "Falha ao consultar dispositivos"); }
    }

    // ---- updates ----
    /// <summary>Tray "update" / balloon: open settings and check right away.</summary>
    public void OpenUpdate()
    {
        SettingsPage = 6;
        IsSettingsOpen = true;
        if (!IsUpdating) _ = CheckUpdates();
    }

    [RelayCommand]
    async System.Threading.Tasks.Task CheckUpdates()
    {
        if (IsUpdating) return;
        UpdateStatus = "Verificando…";
        try
        {
            available = await updates.CheckAsync(runtime.Settings.UpdateFeedUrl, System.Threading.CancellationToken.None);
            IsUpdateAvailable = available is not null;
            UpdateStatus = available is null
                ? $"Você está na versão mais recente ({UpdateService.Current.ToString(3)})."
                : $"Versão {available.Version.ToString(3)} disponível (você tem a {UpdateService.Current.ToString(3)}).";
            UpdateNotes = available?.Manifest.Notes ?? "";
        }
        catch (Exception ex)
        {
            log.LogWarning("Verificação de atualização falhou: {Error}", ex.GetBaseException().Message);
            IsUpdateAvailable = false;
            UpdateStatus = "Não foi possível verificar agora: " + ex.GetBaseException().Message;
        }
    }

    [RelayCommand]
    async System.Threading.Tasks.Task InstallUpdate()
    {
        if (available is null || IsUpdating) return;
        // with a game open the update waits: installing shows the physical controller for a moment and the game would grab it
        var game = runtime.Snap.OpenGame;
        if (!await services.ConfirmAsync($"Atualizar para {available.Version.ToString(3)}?",
                (game is null ? "" : $"{game} está aberto. O download começa agora, e a instalação começa sozinha quando você fechar o jogo. Deixe esta janela aberta ou minimizada.\n\n") +
                "O arquivo será baixado e conferido (SHA-256). O app fecha, instala a versão nova sem abrir janelas e reabre sozinho em cerca de 30 segundos.", "Baixar e atualizar")) return;
        IsUpdating = true;
        UpdateProgress = 0;
        try
        {
            UpdateStatus = "Baixando…";
            var progress = new Progress<double>(p => UpdateProgress = p);
            var msi = await updates.DownloadAsync(available, progress, System.Threading.CancellationToken.None);
            bool waited = false;
            while (runtime.AgentConnected && runtime.Snap.OpenGame is { } open)
            {
                if (!waited) log.LogInformation("Atualização baixada; esperando {Game} fechar", open);
                waited = true;
                UpdateStatus = $"Pronta. Instala sozinha quando você fechar {open}.";
                await System.Threading.Tasks.Task.Delay(1500);
            }
            if (waited) log.LogInformation("Jogo fechado: instalando a atualização");
            // 1st choice: the Helper service installs it silently and reopens the app (it checks the file again itself)
            UpdateStatus = "Conferido. Instalando…";
            var reply = await runtime.InstallUpdateViaServiceAsync(msi, runtime.Settings.RestorePointOnUpdate);
            if (reply?.StartsWith("OK") == true)
            {
                log.LogInformation("Atualização entregue ao serviço: {Reply}", reply);
                services.Toast("Atualizando o GameSir Macros", "O app volta sozinho em alguns segundos.");
                runtime.ExitAgent(); // un-hides the controller and frees the files being replaced
                (System.Windows.Application.Current as App)?.ExitWindow("atualização iniciada");
                return;
            }
            // fallback (service missing, too old or refused): the installer asks for permission, as before
            log.LogWarning("Serviço não instalou a atualização ({Reply}); abrindo o instalador", reply ?? "sem resposta");
            UpdateStatus = "Abrindo o instalador…";
            runtime.ExitAgent();
            updates.StartInstall(msi, runtime.Settings.RestorePointOnUpdate);
            (System.Windows.Application.Current as App)?.ExitWindow("atualização iniciada");
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Atualização falhou");
            UpdateStatus = "A atualização falhou: " + ex.GetBaseException().Message;
            services.Toast("Atualização não instalada", ex.GetBaseException().Message);
        }
        finally { IsUpdating = false; }
    }

    // ---- uninstall ----
    [RelayCommand]
    async System.Threading.Tasks.Task Uninstall()
    {
        if (Uninstaller.InstalledProductCode() is null)
        {
            services.Toast("Instalação não encontrada", "Esta cópia não foi instalada pelo instalador. Use Configurações do Windows › Aplicativos.");
            return;
        }
        var what = "O GameSir Macros e o serviço auxiliar serão removidos e o controle físico volta a aparecer nos jogos."
                   + (UninstallDeleteData ? " Seus perfis, macros e logs serão apagados." : " Seus perfis e macros ficam guardados.")
                   + (UninstallDrivers ? " Os drivers ViGEmBus e HidHide também serão removidos (cada um pede permissão)." : " Os drivers ViGEmBus e HidHide continuam instalados.");
        if (!await services.ConfirmAsync("Desinstalar o GameSir Macros?", what, "Desinstalar")) return;
        bool data = UninstallDeleteData, drivers = UninstallDrivers;
        await System.Threading.Tasks.Task.Run(() => uninstaller.Start(data, drivers));
        (System.Windows.Application.Current as App)?.ExitWindow("desinstalação iniciada");
    }

    public void ReloadAfterSetup()
    {
        LoadProfile(ActiveProfile);
        runtime.ApplyTriggers();
        RefreshStatus();
    }
}
