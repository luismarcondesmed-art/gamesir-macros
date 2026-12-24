using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using GameSirMacros.App.Services;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.ViewModels;

public enum InputSource { Controller, Macro, Back }

/// <summary>An input that is active right now.</summary>
public sealed record InputPill(string Name, InputSource Source)
{
    public bool IsMacro => Source == InputSource.Macro;
    public bool IsBack => Source == InputSource.Back;
}

/// <summary>An input edge for the activity feed.</summary>
public sealed record InputEvent(DateTime Time, string Name, bool Down, InputSource Source)
{
    public string TimeText => Time.ToString("HH:mm:ss.fff");
    public string Text => Name + (Down ? "" : " solto");
    public string SourceText => Source switch { InputSource.Macro => "macro", InputSource.Back => "traseiro", _ => "controle" };
    public bool IsMacro => Source == InputSource.Macro;
    public bool IsBack => Source == InputSource.Back;
}

/// <summary>
/// Samples the physical controller and the virtual pad output at display rate and exposes what is
/// active (for the live controller overlay, the pill strip and the activity feed).
/// </summary>
public sealed partial class InputMonitorViewModel : ObservableObject
{
    static readonly PadButtons[] Order =
    {
        PadButtons.A, PadButtons.B, PadButtons.X, PadButtons.Y, PadButtons.LeftShoulder, PadButtons.RightShoulder,
        PadButtons.DPadUp, PadButtons.DPadDown, PadButtons.DPadLeft, PadButtons.DPadRight,
        PadButtons.LeftThumb, PadButtons.RightThumb, PadButtons.Back, PadButtons.Start, PadButtons.Guide,
    };
    const int TriggerThreshold = 24;
    const double StickThreshold = 0.30;
    public const int FeedCapacity = 60;

    readonly MacroRuntime runtime;
    readonly DispatcherTimer timer;
    readonly HashSet<BackButton> backHeld = new();
    Dictionary<string, InputSource> lastActive = new();
    string lastKey = "";

    public InputMonitorViewModel(MacroRuntime runtime)
    {
        this.runtime = runtime;
        timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(15) };
        timer.Tick += (_, _) => Sample();
        runtime.Engine.TriggerChanged += (_, e) => Application.Current.Dispatcher.BeginInvoke(() =>
        {
            if (e.Down) backHeld.Add(e.Button); else backHeld.Remove(e.Button);
            Push(new InputEvent(DateTime.Now, e.Button.ToString(), e.Down, InputSource.Back));
        });
    }

    int viewers;

    /// <summary>Sampling runs only while some visible window shows live input (none in the tray).</summary>
    public void Attach() { if (++viewers == 1) { runtime.SetLive(true); timer.Start(); Sample(); } }
    public void Detach() { if (viewers > 0 && --viewers == 0) { timer.Stop(); runtime.SetLive(false); } }

    public ObservableCollection<InputPill> Active { get; } = new();
    /// <summary>Most recent first.</summary>
    public ObservableCollection<InputEvent> Feed { get; } = new();

    public PadState Physical { get; private set; }
    public PadState Output { get; private set; }
    public PadButtons MacroButtons { get; private set; }
    public bool[] MacroAxes { get; } = new bool[6];
    public bool IsLive => runtime.Physical.IsConnected || MacroButtons != PadButtons.None;

    [ObservableProperty] bool hasActive;
    [ObservableProperty] long eventCount;

    /// <summary>Raised on the UI thread whenever any sampled value changed.</summary>
    public event EventHandler? Changed;

    bool frozen;

    /// <summary>QA/screenshot only: shows a fixed state instead of live input.</summary>
    public void Preview(PadState physical, PadButtons macroButtons, PadState output, params PadAxis[] macroAxes)
    {
        frozen = true;
        backHeld.Add(BackButton.L4);
        Push(new InputEvent(DateTime.Now, "L4", true, InputSource.Back));
        Physical = physical; Output = output; MacroButtons = macroButtons;
        for (int i = 0; i < 6; i++) MacroAxes[i] = macroAxes.Contains((PadAxis)i);
        Changed?.Invoke(this, EventArgs.Empty);
        Rebuild();
    }

    public void EndPreview() { frozen = false; backHeld.Clear(); Physical = default; Output = default; MacroButtons = default; Array.Clear(MacroAxes); Rebuild(); Changed?.Invoke(this, EventArgs.Empty); }

    void Sample()
    {
        if (frozen) return;
        var phys = runtime.Physical.IsConnected ? runtime.Physical.State : PadState.Neutral;
        var mixer = runtime.Mixer;
        var output = mixer.Output;
        var macro = mixer.OverlayButtons;
        bool axesChanged = false;
        for (int i = 0; i < 6; i++)
        {
            var o = mixer.IsAxisOverridden((PadAxis)i);
            if (o != MacroAxes[i]) { MacroAxes[i] = o; axesChanged = true; }
        }
        if (phys == Physical && output == Output && macro == MacroButtons && !axesChanged) return;
        Physical = phys; Output = output; MacroButtons = macro;
        Changed?.Invoke(this, EventArgs.Empty);
        Rebuild();
    }

    void Rebuild()
    {
        var pills = new List<InputPill>();
        foreach (var b in Enum.GetValues<BackButton>()) if (backHeld.Contains(b)) pills.Add(new(b.IsFace() ? "Shift+" + b : b.ToString(), InputSource.Back));
        foreach (var b in Order)
        {
            if ((Output.Buttons & b) == 0) continue;
            bool fromMacro = (MacroButtons & b) != 0 && (Physical.Buttons & b) == 0;
            pills.Add(new(Names.Of(b), fromMacro ? InputSource.Macro : InputSource.Controller));
        }
        AddTrigger(pills, "LT", Output.LeftTrigger, PadAxis.LeftTrigger);
        AddTrigger(pills, "RT", Output.RightTrigger, PadAxis.RightTrigger);
        AddStick(pills, "LS", Output.LeftX, Output.LeftY, PadAxis.LeftX, PadAxis.LeftY);
        AddStick(pills, "RS", Output.RightX, Output.RightY, PadAxis.RightX, PadAxis.RightY);

        // Edges for the feed (names without the live value so a moving stick doesn't flood it).
        var now = DateTime.Now;
        // LS/RS name both the stick and its click: with both at once the name appears twice
        var active = new Dictionary<string, InputSource>();
        foreach (var p in pills) if (!p.IsBack) active[Key(p.Name)] = p.Source;
        foreach (var (k, src) in active) if (!lastActive.ContainsKey(k)) Push(new InputEvent(now, k, true, src));
        foreach (var (k, src) in lastActive) if (!active.ContainsKey(k)) Push(new InputEvent(now, k, false, src));
        lastActive = active;

        var key = string.Join("|", pills.Select(p => p.Name + (int)p.Source));
        if (key == lastKey) return;
        lastKey = key;
        Active.Clear();
        foreach (var p in pills) Active.Add(p);
        HasActive = Active.Count > 0;
    }

    static string Key(string pillName) { int i = pillName.IndexOf(' '); return i < 0 ? pillName : pillName[..i]; }

    void AddTrigger(List<InputPill> pills, string name, byte value, PadAxis axis)
    {
        if (value < TriggerThreshold) return;
        pills.Add(new($"{name} {value * 100 / 255}%", MacroAxes[(int)axis] ? InputSource.Macro : InputSource.Controller));
    }

    void AddStick(List<InputPill> pills, string name, short x, short y, PadAxis ax, PadAxis ay)
    {
        double fx = x / 32767.0, fy = y / 32767.0, mag = Math.Min(1, Math.Sqrt(fx * fx + fy * fy));
        if (mag < StickThreshold) return;
        string[] arrows = { "→", "↗", "↑", "↖", "←", "↙", "↓", "↘" };
        double ang = Math.Atan2(fy, fx) * 180 / Math.PI;
        int idx = (int)Math.Round(((ang + 360) % 360) / 45) % 8;
        bool macro = MacroAxes[(int)ax] || MacroAxes[(int)ay];
        pills.Add(new($"{name} {arrows[idx]} {(int)(mag * 100)}%", macro ? InputSource.Macro : InputSource.Controller));
    }

    void Push(InputEvent e)
    {
        Feed.Insert(0, e);
        while (Feed.Count > FeedCapacity) Feed.RemoveAt(Feed.Count - 1);
        EventCount++;
        if (e.Source == InputSource.Back) Rebuild();
    }
}
