using System;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.ViewModels;

public sealed partial class StepViewModel : ObservableObject
{
    readonly Action changed;

    public StepViewModel(MacroStep model, Action changed)
    {
        Model = model;
        this.changed = changed;
    }

    public MacroStep Model { get; }

    public StepKind Kind
    {
        get => Model.Kind;
        set
        {
            if (Model.Kind == value) return;
            Model.Kind = value;
            if (value == StepKind.Tap && Model.DurationMs <= 0) Model.DurationMs = 60;
            Notify();
        }
    }

    public PadButtons Button
    {
        get => Model.Button;
        set { if (Model.Button == value) return; Model.Button = value; Notify(); }
    }

    public PadAxis Axis
    {
        get => Model.Axis;
        set { if (Model.Axis == value) return; Model.Axis = value; Notify(); }
    }

    /// <summary>Axis value in percent (-100..100 sticks, 0..100 triggers).</summary>
    public double ValuePercent
    {
        get => Math.Round(100.0 * Model.Value / PadState.MaxValue(Model.Axis));
        set
        {
            var v = (int)Math.Round(value / 100.0 * PadState.MaxValue(Model.Axis));
            if (v == Model.Value) return;
            Model.Value = v; Notify();
        }
    }

    public int DurationMs
    {
        get => Model.DurationMs;
        set { value = Math.Clamp(value, 0, 60_000); if (Model.DurationMs == value) return; Model.DurationMs = value; Notify(); }
    }

    [ObservableProperty] bool isSelected;
    [ObservableProperty] int index;
    /// <summary>Controls still held on the virtual pad after this step (chips in the editor).</summary>
    [ObservableProperty] System.Collections.Generic.IReadOnlyList<string> held = Array.Empty<string>();

    public bool IsButtonStep => Model.Kind is StepKind.Tap or StepKind.Press or StepKind.Release;
    public bool IsWait => Model.Kind == StepKind.Wait;
    public bool IsAxis => Model.Kind == StepKind.Axis;
    public bool HasDuration => Model.Kind is StepKind.Tap or StepKind.Wait or StepKind.Axis;
    public bool IsStickAxis => IsAxis && !PadState.IsTrigger(Model.Axis);
    public bool IsTriggerAxis => IsAxis && PadState.IsTrigger(Model.Axis);
    public double AxisMin => IsStickAxis ? -100 : 1;
    public double AxisMax => IsTriggerAxis ? 99 : 100;
    /// <summary>Slider is shown for sticks, and for triggers in partial mode.</summary>
    public bool ShowAxisSlider => IsStickAxis || (IsTriggerAxis && !IsFullTrigger);

    /// <summary>Trigger pressed all the way (100%) vs. a partial press.</summary>
    public bool IsFullTrigger
    {
        get => IsTriggerAxis && Model.Value >= 255;
        set
        {
            if (!IsTriggerAxis || value == IsFullTrigger) return;
            Model.Value = value ? 255 : 128; // partial starts at 50%
            Notify();
        }
    }

    public bool IsPartialTrigger { get => IsTriggerAxis && !IsFullTrigger; set { if (value) IsFullTrigger = false; } }

    public string Title => Names.Describe(Model);

    public string KindLabel => Model.Kind switch
    {
        StepKind.Tap => "Aperta e solta",
        StepKind.Press => "Mantém apertado",
        StepKind.Release => "Solta o botão",
        StepKind.Wait => "Pausa",
        StepKind.Axis => Model.DurationMs > 0 ? "Mover" : "Mover e manter",
        _ => "",
    };

    public string Glyph => Model.Kind switch
    {
        StepKind.Wait => "",
        StepKind.Axis => Model.Axis switch
        {
            PadAxis.LeftTrigger => "LT", PadAxis.RightTrigger => "RT",
            PadAxis.LeftX or PadAxis.LeftY => "L", _ => "R",
        },
        _ => Names.Of(Model.Button),
    };

    public Brush GlyphBrush => Model.Kind == StepKind.Axis ? Brushes.Gainsboro : ButtonBrush(Model.Button);

    public static Brush ButtonBrush(PadButtons b) => b switch
    {
        PadButtons.A => Frozen(0x6C, 0xC2, 0x4A),
        PadButtons.B => Frozen(0xE5, 0x48, 0x4D),
        PadButtons.X => Frozen(0x3B, 0x8B, 0xF6),
        PadButtons.Y => Frozen(0xF5, 0xC5, 0x42),
        _ => Frozen(0xDA, 0xDA, 0xDA),
    };

    static Brush Frozen(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }

    void Notify()
    {
        OnPropertyChanged(string.Empty); // refresh all derived properties
        changed();
    }
}
