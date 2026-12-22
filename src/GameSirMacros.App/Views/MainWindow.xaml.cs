using System;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using GameSirMacros.App.ViewModels;

namespace GameSirMacros.App.Views;

public partial class MainWindow
{
    readonly DispatcherTimer toastTimer = new() { Interval = TimeSpan.FromSeconds(3.2) };
    Point dragStart;
    StepViewModel? dragItem;

    public MainWindow(MainViewModel vm)
    {
        DataContext = vm;
        InitializeComponent();
        toastTimer.Tick += (_, _) => HideToast();
        IsVisibleChanged += (_, _) => UpdateOnScreen();
        StateChanged += (_, _) => { UpdateOnScreen(); UpdateCaption(); };
        Loaded += (_, _) =>
        {
            Services.SnapLayoutButton.Attach(this, MaxButton, () => OnMaximizeClick(this, new RoutedEventArgs()));
            if (!vm.IsReadOnly) Services.TaskbarIntegration.Attach(this, vm);
        };
    }

    public MainViewModel ViewModel => (MainViewModel)DataContext;

    void OnMinimizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void OnMaximizeClick(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void OnCloseClick(object sender, RoutedEventArgs e) => Close();

    /// <summary>Maximize/restore glyph; when maximized Windows puts the resize border off-screen, so the content is inset by it.</summary>
    void UpdateCaption()
    {
        bool max = WindowState == WindowState.Maximized;
        MaxButton.Content = max ? "" : "";
        MaxButton.ToolTip = max ? "Restaurar" : "Maximizar";
        var b = SystemParameters.WindowResizeBorderThickness;
        Root.Margin = max ? new Thickness(b.Left, b.Top, b.Right, b.Bottom) : new Thickness(0);
    }

    /// <summary>Empty header area: drag the window; double-click maximizes/restores.</summary>
    void OnHeaderMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2) { WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized; return; }
        try { DragMove(); } catch (InvalidOperationException) { }
    }

    void UpdateOnScreen() => ViewModel.SetOnScreen(IsVisible && WindowState != WindowState.Minimized);

    /// <summary>
    /// Closing the window ends this process (its memory goes back to Windows); the macros keep
    /// running in the background agent, which stays in the tray.
    /// </summary>
    public event EventHandler? ClosedToBackground;

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        ClosedToBackground?.Invoke(this, EventArgs.Empty);
    }

    public void ShowToast(string title, string text)
    {
        ToastTitle.Text = title;
        ToastText.Text = text;
        ToastText.Visibility = string.IsNullOrEmpty(text) ? Visibility.Collapsed : Visibility.Visible;
        Toast.Visibility = Visibility.Visible;
        var t = new TranslateTransform(0, 16);
        Toast.RenderTransform = t;
        t.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(16, 0, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } });
        Toast.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(180)));
        toastTimer.Stop();
        toastTimer.Start();
    }

    void HideToast()
    {
        toastTimer.Stop();
        var a = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(250));
        a.Completed += (_, _) => Toast.Visibility = Visibility.Collapsed;
        Toast.BeginAnimation(OpacityProperty, a);
    }

    void NameBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Escape) Keyboard.ClearFocus();
    }

    void Steps_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Delete && e.OriginalSource is not TextBox) { ViewModel.RemoveStepCommand.Execute(null); e.Handled = true; }
    }

    // ---- drag to reorder ----
    void Steps_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        dragItem = null;
        if (e.OriginalSource is DependencyObject d && FindHandle(d) && ItemAt(d) is StepViewModel s)
        {
            dragItem = s;
            dragStart = e.GetPosition(StepList);
        }
    }

    void Steps_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (dragItem is null || e.LeftButton != MouseButtonState.Pressed) return;
        var p = e.GetPosition(StepList);
        if (Math.Abs(p.Y - dragStart.Y) < 4 && Math.Abs(p.X - dragStart.X) < 4) return;
        var item = dragItem;
        dragItem = null;
        DragDrop.DoDragDrop(StepList, item, DragDropEffects.Move);
    }

    void Steps_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(typeof(StepViewModel)) ? DragDropEffects.Move : DragDropEffects.None;
        e.Handled = true;
    }

    void Steps_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(typeof(StepViewModel)) is not StepViewModel s || ViewModel.Selected is null) return;
        int target = ViewModel.Selected.Steps.Count - 1;
        if (e.OriginalSource is DependencyObject d && ItemAt(d) is StepViewModel over)
        {
            target = ViewModel.Selected.Steps.IndexOf(over);
            // dropping on the lower half of a row places the item after it
            if (StepList.ItemContainerGenerator.ContainerFromItem(over) is FrameworkElement c && e.GetPosition(c).Y > c.ActualHeight / 2
                && ViewModel.Selected.Steps.IndexOf(s) > target) target++;
        }
        ViewModel.MoveStep(s, target);
    }

    static bool FindHandle(DependencyObject d)
    {
        for (var x = d; x is not null && x is not ListBoxItem; x = VisualTreeHelper.GetParent(x))
            if (x is FrameworkElement { Tag: "DragHandle" }) return true;
        return false;
    }

    object? ItemAt(DependencyObject d)
    {
        var c = ItemsControl.ContainerFromElement(StepList, d);
        return c is null ? null : StepList.ItemContainerGenerator.ItemFromContainer(c);
    }
}
