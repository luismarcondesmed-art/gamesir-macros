using System;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using GameSirMacros.App.ViewModels;
using GameSirMacros.App.Views;
using GameSirMacros.Infrastructure.Drivers;
using GameSirMacros.Infrastructure.Logging;
using GameSirMacros.Infrastructure.Platform;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace GameSirMacros.App.Services;

/// <summary>UI-level services the view models use (windows, dialogs, toasts).</summary>
public sealed class AppServices(IServiceProvider sp, ShellService shell, HidHideService hidHide, MacroRuntime runtime, ILogger<AppServices> log)
{
    LogWindow? logWindow;

    public ShellService Shell { get; } = shell;
    public HidHideService HidHide { get; } = hidHide;
    public RemoteCloak Cloak => runtime.Cloak;

    MainWindow? Main => Application.Current.Windows.OfType<MainWindow>().FirstOrDefault();

    public void Toast(string title, string text)
    {
        log.LogInformation("Aviso na tela: {Title} — {Text}", title, text);
        var w = Main;
        if (w is { IsVisible: true }) w.ShowToast(title, text);
        else (Application.Current as App)?.TrayBalloon(title, text);
    }

    public async Task<bool> ConfirmAsync(string title, string message, string primary)
    {
        var box = new Wpf.Ui.Controls.MessageBox
        {
            Title = title,
            Content = message,
            PrimaryButtonText = primary,
            CloseButtonText = "Cancelar",
        };
        var r = await box.ShowDialogAsync();
        log.LogInformation("Confirmação \"{Title}\": {Result}", title, r);
        return r == Wpf.Ui.Controls.MessageBoxResult.Primary;
    }

    StatusWindow? statusWindow;

    public void ShowStatus()
    {
        if (statusWindow is null)
        {
            statusWindow = sp.GetRequiredService<StatusWindow>();
            if (Main is { IsVisible: true } m) statusWindow.Owner = m;
            else statusWindow.WindowStartupLocation = WindowStartupLocation.CenterScreen;
            statusWindow.Closed += (_, _) => statusWindow = null;
            statusWindow.Show();
        }
        else
        {
            if (statusWindow.WindowState == WindowState.Minimized) statusWindow.WindowState = WindowState.Normal;
            statusWindow.Activate();
        }
    }

    public void ShowLogs()
    {
        if (logWindow is null)
        {
            logWindow = sp.GetRequiredService<LogWindow>();
            if (Main is { IsVisible: true } m) logWindow.Owner = m;
            logWindow.Closed += (_, _) => logWindow = null;
            logWindow.Show();
        }
        else
        {
            if (logWindow.WindowState == WindowState.Minimized) logWindow.WindowState = WindowState.Normal;
            logWindow.Activate();
        }
    }

    public bool ShowSetup()
    {
        var w = sp.GetRequiredService<SetupWindow>();
        if (Main is { IsVisible: true } m) w.Owner = m;
        else w.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        var ok = w.ShowDialog() == true;
        Main?.ViewModel.ReloadAfterSetup();
        return ok;
    }

    public void ExportDiagnostics()
    {
        runtime.ExportDiagnosticsAsync().ContinueWith(t =>
        {
            Application.Current.Dispatcher.Invoke(() =>
            {
                var (path, error) = t.IsFaulted ? (null, t.Exception?.GetBaseException().Message) : t.Result;
                if (path is null)
                {
                    log.LogError("Falha ao exportar diagnóstico: {Error}", error);
                    Toast("Falha ao exportar", error ?? "");
                    return;
                }
                Toast("Diagnóstico exportado", System.IO.Path.GetFileName(path) + " na Área de Trabalho");
                Shell.Select(path);
            });
        });
    }
}
