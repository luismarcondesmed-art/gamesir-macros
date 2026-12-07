using GameSirMacros.App.ViewModels;

namespace GameSirMacros.App.Views;

public partial class SetupWindow
{
    public SetupWindow(SetupViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        vm.Finished += (_, _) => { DialogResult = true; };
        Closed += (_, _) => vm.Dispose();
    }

    public SetupViewModel ViewModel => (SetupViewModel)DataContext;
}
