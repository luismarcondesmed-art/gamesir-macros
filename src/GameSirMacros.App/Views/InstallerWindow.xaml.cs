using System;
using System.Threading.Tasks;
using System.Windows;
using GameSirMacros.App.Services;

namespace GameSirMacros.App.Views;

/// <summary>Install / uninstall wizard (one screen). See <see cref="Installer"/>.</summary>
public partial class InstallerWindow
{
    readonly bool uninstall;
    bool done, busy;

    public InstallerWindow(bool uninstall)
    {
        this.uninstall = uninstall;
        InitializeComponent();
        var version = typeof(InstallerWindow).Assembly.GetName().Version?.ToString(3);
        PathText.Text = Installer.InstallDir;
        if (uninstall)
        {
            Title = "Desinstalar · GameSir Macros";
            Heading.Text = "Desinstalar GameSir Macros";
            VersionText.Text = "Versão " + version;
            Intro.Text = "Remove o app, o serviço auxiliar, os atalhos e o início automático. O controle volta a aparecer para os jogos. O Windows pede permissão uma vez.";
            InstallOptions.Visibility = Visibility.Collapsed;
            UninstallOptions.Visibility = Visibility.Visible;
            PrimaryButton.Content = "Desinstalar";
        }
        else
        {
            var installed = Installer.InstalledVersion;
            VersionText.Text = installed is null ? "Versão " + version : $"Versão {version} · instalada: {installed}";
            Intro.Text = installed is null
                ? "O Windows pede permissão uma vez: o app vai para Arquivos de Programas junto com o serviço que liga e desliga o HidHide sozinho. Suas macros e configurações ficam onde estão."
                : "Atualiza a instalação atual. Suas macros e configurações são mantidas; se o app estiver aberto, ele será fechado e reaberto.";
            AutostartBox.IsChecked = Installer.AutostartEnabled;
            PrimaryButton.Content = installed is null ? "Instalar" : "Atualizar";
        }
    }

    async void OnPrimary(object sender, RoutedEventArgs e)
    {
        if (done) { Close(); return; }
        if (busy) return;
        busy = true;
        PrimaryButton.IsEnabled = CancelButton.IsEnabled = OptionsCard.IsEnabled = false;
        ProgressPanel.Visibility = Visibility.Visible;
        ErrorText.Visibility = Visibility.Collapsed;
        void Report(string s) => Dispatcher.BeginInvoke(() => ProgressText.Text = s);
        try
        {
            if (uninstall)
            {
                bool deleteData = DeleteDataBox.IsChecked == true;
                await Task.Run(() => Installer.Uninstall(deleteData, Report));
                ProgressText.Text = "GameSir Macros foi removido.";
            }
            else
            {
                var o = new Installer.Options(DesktopBox.IsChecked == true, AutostartBox.IsChecked == true, LaunchBox.IsChecked == true);
                await Task.Run(() => Installer.Install(o, Report));
                ProgressText.Text = "Instalado. Procure \"GameSir Macros\" no menu Iniciar.";
            }
            done = true;
            Ring.Visibility = Visibility.Collapsed;
            PrimaryButton.Content = "Concluir";
            PrimaryButton.IsEnabled = true;
        }
        catch (Exception ex)
        {
            Ring.Visibility = Visibility.Collapsed;
            ErrorText.Text = "Não foi possível concluir: " + ex.Message;
            ErrorText.Visibility = Visibility.Visible;
            PrimaryButton.IsEnabled = CancelButton.IsEnabled = OptionsCard.IsEnabled = true;
        }
        finally { busy = false; }
    }

    void OnCancel(object sender, RoutedEventArgs e) { if (!busy) Close(); }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (busy) e.Cancel = true;
        base.OnClosing(e);
    }
}
