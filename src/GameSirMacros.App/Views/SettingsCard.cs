using System.Windows;
using System.Windows.Controls;
using Wpf.Ui.Controls;

namespace GameSirMacros.App.Views;

/// <summary>One setting, laid out like the Windows 11 Settings app: icon, title and description on the left,
/// the control (Content) on the right, and an optional block underneath (Below).</summary>
public sealed class SettingsCard : ContentControl
{
    public static readonly DependencyProperty HeaderProperty = DependencyProperty.Register(nameof(Header), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));
    public static readonly DependencyProperty DescriptionProperty = DependencyProperty.Register(nameof(Description), typeof(string), typeof(SettingsCard), new PropertyMetadata(""));
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(nameof(Icon), typeof(SymbolRegular), typeof(SettingsCard), new PropertyMetadata(SymbolRegular.Settings24));
    public static readonly DependencyProperty BelowProperty = DependencyProperty.Register(nameof(Below), typeof(object), typeof(SettingsCard));

    public string Header { get => (string)GetValue(HeaderProperty); set => SetValue(HeaderProperty, value); }
    public string Description { get => (string)GetValue(DescriptionProperty); set => SetValue(DescriptionProperty, value); }
    public SymbolRegular Icon { get => (SymbolRegular)GetValue(IconProperty); set => SetValue(IconProperty, value); }
    public object? Below { get => GetValue(BelowProperty); set => SetValue(BelowProperty, value); }
}
