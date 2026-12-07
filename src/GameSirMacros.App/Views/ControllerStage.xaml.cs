using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using GameSirMacros.App.ViewModels;

namespace GameSirMacros.App.Views;

public partial class ControllerStage : UserControl
{
    public ControllerStage() => InitializeComponent();

    void Paddle_Click(object sender, MouseButtonEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: BindingViewModel b } && DataContext is MainViewModel vm)
            vm.SelectCommand.Execute(b);
    }
}
