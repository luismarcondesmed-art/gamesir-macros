// Backing fields are set directly on purpose where a load must not trigger the save in On…Changed.
#pragma warning disable MVVMTK0034
using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameSirMacros.App.Services;
using GameSirMacros.Core.Domain;
using GameSirMacros.Infrastructure.Persistence;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;

namespace GameSirMacros.App.ViewModels;

/// <summary>3.0: games per profile, Shift layer, theme, export/import, background updates.</summary>
public sealed partial class MainViewModel
{
    public static readonly string[] ShiftChoices = { "Nenhum", "L4", "L5", "R4", "R5", "Share" };
    public string[] ShiftOptions => ShiftChoices;

    public ObservableCollection<string> Games { get; } = new();
    public ObservableCollection<string> RecentApps { get; } = new();

    [ObservableProperty] bool autoProfile;
    [ObservableProperty] bool autoUpdate;
    [ObservableProperty] bool restorePointOnUpdate;
    [ObservableProperty] bool fixGhostRb;
    [ObservableProperty] bool ghostRbStrict;
    [ObservableProperty] bool fastPolling;
    [ObservableProperty] bool stepAsideInXboxMode;
    [ObservableProperty] bool overlayEnabled;
    [ObservableProperty] int overlayPositionIndex;
    [ObservableProperty] int overlayOpacity;
    [ObservableProperty] bool overlayDetailed;
    /// <summary>Same order as <see cref="OverlayPosition"/>.</summary>
    public string[] OverlayPositions { get; } = { "Canto superior direito", "Canto superior esquerdo", "Canto inferior direito", "Canto inferior esquerdo", "Centro, no topo" };
    [ObservableProperty] bool notificationsEnabled;
    [ObservableProperty] bool windowsPaddlesEnabled;
    [ObservableProperty] bool captureLastPlay;
    public PaddleActionViewModel[] PaddleActions { get; private set; } = Array.Empty<PaddleActionViewModel>();
    [ObservableProperty] int themeIndex;
    [ObservableProperty] bool useSystemAccent;
    [ObservableProperty] string shiftChoice = "Nenhum";
    /// <summary>Editing the layer used while the Shift button is held.</summary>
    [ObservableProperty] bool editingShift;
    /// <summary>Stage shows the back of the controller (where the back buttons are).</summary>
    [ObservableProperty] bool showBack;
    public bool Stage2DFront => !ShowBack;
    public bool Stage2DBack => ShowBack;
    partial void OnShowBackChanged(bool value) { OnPropertyChanged(nameof(Stage2DFront)); OnPropertyChanged(nameof(Stage2DBack)); }
    [ObservableProperty] string? recentApp;
    [ObservableProperty] string autoProfileText = "";

    public bool HasShift => ShiftChoice != "Nenhum";
    public string ActiveProfileName => CurrentProfile.Name;
    /// <summary>Screenshot run: nothing outside the window may change.</summary>
    public bool IsReadOnly => runtime.ReadOnly;
    Profile CurrentProfile => runtime.Settings.Profiles[ActiveProfile];

    void InitV3()
    {
        var s = runtime.Settings;
        autoProfile = s.AutoProfile;
        autoUpdate = s.AutoUpdate;
        restorePointOnUpdate = s.RestorePointOnUpdate;
        fixGhostRb = s.FixGhostRbOnDpadDown;
        ghostRbStrict = s.GhostRbStrict;
        fastPolling = s.FastPolling;
        stepAsideInXboxMode = s.StepAsideInXboxMode;
        overlayEnabled = s.OverlayEnabled;
        overlayPositionIndex = (int)s.OverlayPosition;
        overlayOpacity = s.OverlayOpacity;
        overlayDetailed = s.OverlayDetailed;
        notificationsEnabled = s.Notifications;
        windowsPaddlesEnabled = s.WindowsPaddles.Enabled;
        captureLastPlay = s.CaptureLastPlay;
        PaddleActions = BackButtons.Paddles.Select(b => new PaddleActionViewModel(runtime, b)).ToArray();
        themeIndex = (int)s.Theme;
        useSystemAccent = s.UseSystemAccent;
    }

    /// <summary>Called by LoadProfile: games and Shift of the profile now shown.</summary>
    void LoadProfileExtras(Profile p)
    {
        Games.Clear();
        foreach (var g in p.Games) Games.Add(g);
        shiftChoice = p.ShiftButton?.ToString() ?? "Nenhum";
        OnPropertyChanged(nameof(ShiftChoice));
        OnPropertyChanged(nameof(ActiveProfileName));
        OnPropertyChanged(nameof(HasShift));
        if (!HasShift && editingShift) { editingShift = false; OnPropertyChanged(nameof(EditingShift)); }
    }

    void RefreshV3Live()
    {
        var game = runtime.AutoProfileGame;
        AutoProfileText = game is null ? "" : $"Perfil automático · {game}";
    }

    partial void OnAutoProfileChanged(bool value) { runtime.Settings.AutoProfile = value; runtime.SaveSoon(); log.LogInformation("Perfil automático por jogo: {On}", value); }
    /// <summary>The tray changed an option: show it (values equal to the agent's, so nothing is sent back changed).</summary>
    void SyncTrayOptions()
    {
        var s = runtime.Settings;
        OverlayEnabled = s.OverlayEnabled; OverlayPositionIndex = (int)s.OverlayPosition; AutoProfile = s.AutoProfile; NotificationsEnabled = s.Notifications;
        SyncV41();
    }

    partial void OnNotificationsEnabledChanged(bool value) { runtime.Settings.Notifications = value; runtime.SaveSoon(); log.LogInformation("Notificações do Windows: {On}", value); }
    partial void OnWindowsPaddlesEnabledChanged(bool value) { runtime.Settings.WindowsPaddles.Enabled = value; runtime.SaveSoon(); log.LogInformation("Pás no Windows: {On}", value); }
    partial void OnCaptureLastPlayChanged(bool value) { runtime.Settings.CaptureLastPlay = value; runtime.SaveSoon(); log.LogInformation("Guardar a última jogada: {On}", value); }
    partial void OnOverlayEnabledChanged(bool value) { runtime.Settings.OverlayEnabled = value; runtime.SaveSoon(); log.LogInformation("Painel sobre o jogo: {On}", value); }
    partial void OnOverlayPositionIndexChanged(int value)
    {
        if (value < 0 || value >= OverlayPositions.Length) return;
        runtime.Settings.OverlayPosition = (OverlayPosition)value; runtime.SaveSoon(); log.LogInformation("Posição do painel: {Where}", OverlayPositions[value]);
    }
    partial void OnOverlayOpacityChanged(int value) { runtime.Settings.OverlayOpacity = value; runtime.SaveSoon(); }
    partial void OnOverlayDetailedChanged(bool value) { runtime.Settings.OverlayDetailed = value; runtime.SaveSoon(); log.LogInformation("Painel com detalhes: {On}", value); }
    partial void OnFixGhostRbChanged(bool value) { runtime.Settings.FixGhostRbOnDpadDown = value; runtime.SaveSoon(); log.LogInformation("Correção do RB fantasma no direcional ↓: {On}", value); }
    partial void OnGhostRbStrictChanged(bool value) { runtime.Settings.GhostRbStrict = value; runtime.SaveSoon(); log.LogInformation("RB fantasma, modo estrito: {On}", value); }
    partial void OnFastPollingChanged(bool value) { runtime.Settings.FastPolling = value; runtime.SaveSoon(); log.LogInformation("Leitura rápida do controle: {On}", value); }
    partial void OnStepAsideInXboxModeChanged(bool value) { runtime.Settings.StepAsideInXboxMode = value; runtime.SaveSoon(); log.LogInformation("Sair do caminho no modo Xbox: {On}", value); }
    partial void OnAutoUpdateChanged(bool value) { runtime.Settings.AutoUpdate = value; runtime.SaveSoon(); log.LogInformation("Atualização automática ao fechar: {On}", value); }
    partial void OnRestorePointOnUpdateChanged(bool value) { runtime.Settings.RestorePointOnUpdate = value; runtime.SaveSoon(); log.LogInformation("Ponto de restauração ao atualizar: {On}", value); }
    partial void OnThemeIndexChanged(int value)
    {
        runtime.Settings.Theme = (AppTheme)Math.Clamp(value, 0, 2);
        runtime.SaveSoon();
        ThemeService.Apply(runtime.Settings.Theme, runtime.Settings.UseSystemAccent);
    }
    partial void OnUseSystemAccentChanged(bool value)
    {
        runtime.Settings.UseSystemAccent = value;
        runtime.SaveSoon();
        ThemeService.Apply(runtime.Settings.Theme, value);
    }

    partial void OnShiftChoiceChanged(string value)
    {
        var p = CurrentProfile;
        p.ShiftButton = Enum.TryParse<BackButton>(value, out var b) ? b : null;
        runtime.ProfileEdited();
        OnPropertyChanged(nameof(HasShift));
        if (!HasShift && EditingShift) EditingShift = false;
        log.LogInformation("{Profile}: botão Shift = {Shift}", p.Name, value);
    }

    partial void OnEditingShiftChanged(bool value) => LoadProfile(ActiveProfile);
    partial void OnIsSettingsOpenChanged(bool value) { if (value) RefreshRecentApps(); }

    /// <summary>Recent apps seen in front (from the agent), offered as games to add.</summary>
    public void RefreshRecentApps()
    {
        RecentApps.Clear();
        foreach (var a in runtime.RecentApps.Where(a => !CurrentProfile.Games.Contains(a, StringComparer.OrdinalIgnoreCase))) RecentApps.Add(a);
        RecentApp = RecentApps.FirstOrDefault();
    }

    void AddGameName(string exe)
    {
        var name = Profile.NormalizeGame(exe);
        foreach (var other in runtime.Settings.Profiles.Where(x => x != CurrentProfile)) other.Games.RemoveAll(g => g.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (!CurrentProfile.Games.Contains(name, StringComparer.OrdinalIgnoreCase)) CurrentProfile.Games.Add(name);
        runtime.ProfileEdited();
        LoadProfileExtras(CurrentProfile);
        RefreshRecentApps();
        log.LogInformation("{Profile}: jogo {Game} adicionado", CurrentProfile.Name, name);
    }

    [RelayCommand] void AddRecentGame() { if (!string.IsNullOrWhiteSpace(RecentApp)) AddGameName(RecentApp); }

    [RelayCommand]
    void BrowseGame()
    {
        var dlg = new OpenFileDialog { Title = "Escolha o executável do jogo", Filter = "Programas (*.exe)|*.exe" };
        if (dlg.ShowDialog() == true) AddGameName(dlg.FileName);
    }

    [RelayCommand]
    void RemoveGame(string game)
    {
        CurrentProfile.Games.RemoveAll(g => g.Equals(game, StringComparison.OrdinalIgnoreCase));
        runtime.ProfileEdited();
        LoadProfileExtras(CurrentProfile);
        RefreshRecentApps();
    }

    [RelayCommand]
    void ExportProfile()
    {
        var p = CurrentProfile;
        var dlg = new SaveFileDialog { Title = "Exportar perfil", Filter = "Perfil do GameSir Macros (*.json)|*.json", FileName = $"{p.Name}.gsmacros.json" };
        if (dlg.ShowDialog() != true) return;
        try { JsonSettingsStore.ExportProfile(p, dlg.FileName); services.Toast("Perfil exportado", Path.GetFileName(dlg.FileName)); }
        catch (Exception ex) { log.LogError(ex, "Falha ao exportar perfil"); services.Toast("Não foi possível exportar", ex.Message); }
    }

    [RelayCommand]
    void ImportProfile()
    {
        var dlg = new OpenFileDialog { Title = "Importar perfil", Filter = "Perfil do GameSir Macros (*.json)|*.json" };
        if (dlg.ShowDialog() != true) return;
        try
        {
            var imported = JsonSettingsStore.ImportProfile(dlg.FileName);
            if (System.Windows.MessageBox.Show($"Substituir as macros do perfil \"{CurrentProfile.Name}\" pelas do arquivo?\n\nO conteúdo atual deste perfil será perdido (exporte-o antes se quiser guardar).", "Importar perfil", System.Windows.MessageBoxButton.YesNo, System.Windows.MessageBoxImage.Question) != System.Windows.MessageBoxResult.Yes) return;
            var name = CurrentProfile.Name; // the slot keeps its name; the content is replaced
            imported.Name = name;
            // A game can belong to one profile only.
            foreach (var other in runtime.Settings.Profiles.Where(x => x != CurrentProfile))
                other.Games.RemoveAll(g => imported.Games.Contains(g, StringComparer.OrdinalIgnoreCase));
            runtime.Settings.Profiles[ActiveProfile] = imported;
            runtime.ProfileEdited();
            LoadProfile(ActiveProfile);
            services.Toast("Perfil importado", $"{Path.GetFileName(dlg.FileName)} → {name}");
            log.LogInformation("Perfil importado de {File} para {Profile}", dlg.FileName, name);
        }
        catch (Exception ex) { log.LogError(ex, "Falha ao importar perfil"); services.Toast("Não foi possível importar", ex.GetBaseException().Message); }
    }
}
