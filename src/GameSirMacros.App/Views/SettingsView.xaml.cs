namespace GameSirMacros.App.Views;

/// <summary>Settings page: categories on the left, one card per setting on the right.</summary>
public partial class SettingsView
{
    public SettingsView()
    {
        InitializeComponent();
        // a new category starts at its top
        DataContextChanged += (_, _) => { if (DataContext is ViewModels.MainViewModel vm) vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.SettingsPage)) Scroll.ScrollToTop(); }; };
    }
}
