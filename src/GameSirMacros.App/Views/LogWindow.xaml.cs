using System;
using GameSirMacros.App.ViewModels;

namespace GameSirMacros.App.Views;

public partial class LogWindow
{
    readonly LogViewModel vm;

    public LogWindow(LogViewModel vm)
    {
        this.vm = vm;
        DataContext = vm;
        InitializeComponent();
        vm.EntriesAppended += (_, _) =>
        {
            if (vm.AutoScroll && vm.Entries.Count > 0) List.ScrollIntoView(vm.Entries[^1]);
        };
        Loaded += (_, _) => { if (vm.Entries.Count > 0) List.ScrollIntoView(vm.Entries[^1]); };
        Closed += (_, _) => vm.Dispose();
    }
}
