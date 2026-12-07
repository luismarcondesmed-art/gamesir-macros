using System.Windows.Input;
using GameSirMacros.App.ViewModels;

namespace GameSirMacros.App.Views;

public partial class StatusWindow
{
    public StatusWindow(StatusViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        vm.Monitor.Attach();
        Closed += (_, _) => { vm.Monitor.Detach(); vm.Dispose(); };
    }
}
