using System;
using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using GameSirMacros.App.Services;
using GameSirMacros.Infrastructure.Logging;

namespace GameSirMacros.App.ViewModels;

public enum LogFilter { All, Info, Warnings, Errors }

public sealed partial class LogViewModel : ObservableObject, IDisposable
{
    const int MaxVisible = 5000;
    readonly InMemoryLogSink sink;
    readonly AppServices services;
    readonly ConcurrentQueue<LogEntry> pending = new();
    readonly DispatcherTimer flush;

    public LogViewModel(InMemoryLogSink sink, AppServices services)
    {
        this.sink = sink;
        this.services = services;
        flush = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(150) };
        // Runs only while lines are arriving (it ticked 7x/s with nothing to do before).
        flush.Tick += (_, _) => { Flush(); flush.Stop(); Volatile.Write(ref armed, 0); if (!pending.IsEmpty) Arm(); };
        sink.Emitted += OnEmitted;
        Rebuild();
    }

    public ObservableCollection<LogEntry> Entries { get; } = new();
    public event EventHandler? EntriesAppended;

    [ObservableProperty] LogFilter filter = LogFilter.All;
    [ObservableProperty] string search = "";
    [ObservableProperty] bool autoScroll = true;
    [ObservableProperty] int total;
    [ObservableProperty] int warnings;
    [ObservableProperty] int errors;

    public string Folder => LogSetup.Folder;

    partial void OnFilterChanged(LogFilter value) => Rebuild();
    partial void OnSearchChanged(string value) => Rebuild();

    int armed;
    void OnEmitted(LogEntry e) { pending.Enqueue(e); Arm(); }
    void Arm() { if (Interlocked.Exchange(ref armed, 1) == 0) flush.Dispatcher.BeginInvoke(flush.Start, DispatcherPriority.Background); }

    bool Matches(LogEntry e)
    {
        bool level = Filter switch
        {
            LogFilter.Info => e.Level >= LogLevelKind.Information,
            LogFilter.Warnings => e.Level >= LogLevelKind.Warning,
            LogFilter.Errors => e.Level >= LogLevelKind.Error,
            _ => true,
        };
        return level && (string.IsNullOrWhiteSpace(Search)
            || e.Message.Contains(Search, StringComparison.OrdinalIgnoreCase)
            || e.Module.Contains(Search, StringComparison.OrdinalIgnoreCase));
    }

    void Rebuild()
    {
        while (pending.TryDequeue(out _)) { }
        var all = sink.Snapshot();
        Entries.Clear();
        foreach (var e in all.Where(Matches).TakeLast(MaxVisible)) Entries.Add(e);
        Total = all.Count;
        Warnings = all.Count(e => e.Level == LogLevelKind.Warning);
        Errors = all.Count(e => e.Level >= LogLevelKind.Error);
        EntriesAppended?.Invoke(this, EventArgs.Empty);
    }

    void Flush()
    {
        if (pending.IsEmpty) return;
        bool added = false;
        while (pending.TryDequeue(out var e))
        {
            Total++;
            if (e.Level == LogLevelKind.Warning) Warnings++;
            if (e.Level >= LogLevelKind.Error) Errors++;
            if (!Matches(e)) continue;
            Entries.Add(e);
            added = true;
        }
        while (Entries.Count > MaxVisible) Entries.RemoveAt(0);
        if (added) EntriesAppended?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand] void OpenFolder() => services.Shell.OpenFolder(Folder);
    [RelayCommand] void Export() => services.ExportDiagnostics();
    [RelayCommand]
    void Copy()
    {
        Clipboard.SetText(string.Join(Environment.NewLine, Entries.Select(e => e.ToString())));
        services.Toast("Logs copiados", $"{Entries.Count} linhas na área de transferência.");
    }

    public void Dispose()
    {
        flush.Stop();
        sink.Emitted -= OnEmitted;
    }
}
