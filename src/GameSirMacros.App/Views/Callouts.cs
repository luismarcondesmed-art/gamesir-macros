using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using GameSirMacros.App.ViewModels;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.Views;

/// <summary>
/// Nexus-style callouts: a round labelled chip per control, joined to the control by a thin leader.
/// Coordinates are stage coordinates (1100×720 stage, controller art at 283,130 scaled 0.62).
/// </summary>
public sealed record Callout(string Label, Point Chip, Point[] Path, Func<InputMonitorViewModel, Color?> Active);

public static class StageLayout
{
    public const double ArtLeft = 283, ArtTop = 150, Scale = 0.62;
    public static Point S(double x, double y) => new(ArtLeft + x * Scale, ArtTop + y * Scale);

    static readonly Color White = Colors.White, Red = Color.FromRgb(0xFF, 0x3B, 0x45);

    static Func<InputMonitorViewModel, Color?> Btn(PadButtons b) => m =>
        (m.Output.Buttons & b) == 0 ? null : (m.MacroButtons & b) != 0 && (m.Physical.Buttons & b) == 0 ? Red : White;

    static Func<InputMonitorViewModel, Color?> Trig(bool left) => m =>
    {
        var v = left ? m.Output.LeftTrigger : m.Output.RightTrigger;
        if (v < 24) return null;
        return m.MacroAxes[(int)(left ? PadAxis.LeftTrigger : PadAxis.RightTrigger)] ? Red : White;
    };

    static Func<InputMonitorViewModel, Color?> Stick(bool left) => m =>
    {
        var click = Btn(left ? PadButtons.LeftThumb : PadButtons.RightThumb)(m);
        if (click is not null) return click;
        double x = (left ? m.Output.LeftX : m.Output.RightX) / 32767.0, y = (left ? m.Output.LeftY : m.Output.RightY) / 32767.0;
        if (Math.Sqrt(x * x + y * y) < 0.3) return null;
        bool macro = left ? m.MacroAxes[(int)PadAxis.LeftX] || m.MacroAxes[(int)PadAxis.LeftY] : m.MacroAxes[(int)PadAxis.RightX] || m.MacroAxes[(int)PadAxis.RightY];
        return macro ? Red : White;
    };

    static Point P(double x, double y) => new(x, y);

    const double LX = 190, RX = 910, TopY = 40;

    public static readonly IReadOnlyList<Callout> Callouts = new Callout[]
    {
        // top row (View · [L5] · Share · [R5] · Menu)
        new("View", P(360, TopY), new[] { P(360, TopY + 20), S(327, 97) }, Btn(PadButtons.Back)),
        new("Share", P(550, TopY), new[] { P(550, TopY + 20), S(431, 193) }, _ => null),
        new("Menu", P(740, TopY), new[] { P(740, TopY + 20), S(532, 97) }, Btn(PadButtons.Start)),
        // left column
        new("LT", P(LX, 170), new[] { P(LX + 22, 170), P(330, 170), S(190, -28) }, Trig(true)),
        new("LB", P(LX, 225), new[] { P(LX + 22, 225), P(330, 225), S(190, 30) }, Btn(PadButtons.LeftShoulder)),
        new("LS", P(LX, 280), new[] { P(LX + 22, 280), P(340, 280), S(211, 170) }, Stick(true)),
        new("↑", P(LX, 335), new[] { P(LX + 22, 335), P(400, 335), S(315, 262) }, Btn(PadButtons.DPadUp)),
        new("←", P(LX, 390), new[] { P(LX + 22, 390), P(410, 390), S(268, 308) }, Btn(PadButtons.DPadLeft)),
        new("↓", P(LX, 445), new[] { P(LX + 22, 445), P(330, 445), S(315, 355) }, Btn(PadButtons.DPadDown)),
        new("→", P(LX, 500), new[] { P(LX + 22, 500), P(330, 500), S(362, 308) }, Btn(PadButtons.DPadRight)),
        // right column
        new("RT", P(RX, 170), new[] { P(RX - 22, 170), P(770, 170), S(672, -28) }, Trig(false)),
        new("RB", P(RX, 225), new[] { P(RX - 22, 225), P(770, 225), S(672, 30) }, Btn(PadButtons.RightShoulder)),
        new("Y", P(RX, 280), new[] { P(RX - 22, 280), P(800, 280), S(652, 113) }, Btn(PadButtons.Y)),
        new("B", P(RX, 335), new[] { P(RX - 22, 335), P(770, 335), S(710, 172) }, Btn(PadButtons.B)),
        new("A", P(RX, 390), new[] { P(RX - 22, 390), P(770, 390), S(652, 230) }, Btn(PadButtons.A)),
        new("X", P(RX, 445), new[] { P(RX - 22, 445), P(780, 445), S(594, 172) }, Btn(PadButtons.X)),
        new("RS", P(RX, 500), new[] { P(RX - 22, 500), P(760, 500), S(541, 302) }, Stick(false)),
    };

    static Point WithY(this Point p, double y) => new(p.X, y);

    /// <summary>Back buttons: chip centre and the point the leader ends at (paddle / upper button).</summary>
    public static Point BackChip(BackButton b) => b switch
    {
        BackButton.L5 => P(455, TopY),
        BackButton.R5 => P(645, TopY),
        BackButton.L4 => P(360, 600),
        _ => P(740, 600),
    };

    public static Point BackTarget(BackButton b) => b switch
    {
        BackButton.L5 => S(255, 18),
        BackButton.R5 => S(607, 18),
        BackButton.L4 => P(360, 548),
        _ => P(740, 548),
    };
}

/// <summary>Draws the callout leaders (under the art) or the chips and target dots (over the art).</summary>
public sealed class CalloutLayer : FrameworkElement
{
    public static readonly DependencyProperty MonitorProperty = DependencyProperty.Register(
        nameof(Monitor), typeof(InputMonitorViewModel), typeof(CalloutLayer), new PropertyMetadata(null, OnMonitorChanged));
    public InputMonitorViewModel? Monitor { get => (InputMonitorViewModel?)GetValue(MonitorProperty); set => SetValue(MonitorProperty, value); }

    public bool Leaders { get; set; }

    // Theme colours (set with DynamicResource in the stage), so chips read well on light and dark.
    public static readonly DependencyProperty ChipBrushProperty = DependencyProperty.Register(nameof(ChipBrush), typeof(Brush), typeof(CalloutLayer),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x24, 0x24, 0x24)), FrameworkPropertyMetadataOptions.AffectsRender, OnTheme));
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(nameof(LineBrush), typeof(Brush), typeof(CalloutLayer),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0x48, 0x48, 0x48)), FrameworkPropertyMetadataOptions.AffectsRender, OnTheme));
    public static readonly DependencyProperty TextBrushProperty = DependencyProperty.Register(nameof(TextBrush), typeof(Brush), typeof(CalloutLayer),
        new FrameworkPropertyMetadata(new SolidColorBrush(Color.FromRgb(0xD0, 0xD0, 0xD0)), FrameworkPropertyMetadataOptions.AffectsRender, OnTheme));
    public Brush ChipBrush { get => (Brush)GetValue(ChipBrushProperty); set => SetValue(ChipBrushProperty, value); }
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    public Brush TextBrush { get => (Brush)GetValue(TextBrushProperty); set => SetValue(TextBrushProperty, value); }
    /// <summary>Chip of a control pressed on the controller (light on dark, dark on light).</summary>
    public static readonly DependencyProperty ActiveBrushProperty = DependencyProperty.Register(nameof(ActiveBrush), typeof(Brush), typeof(CalloutLayer),
        new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.AffectsRender, OnTheme));
    public Brush ActiveBrush { get => (Brush)GetValue(ActiveBrushProperty); set => SetValue(ActiveBrushProperty, value); }
    static void OnTheme(DependencyObject d, DependencyPropertyChangedEventArgs e) { var o = (CalloutLayer)d; o.line = null; o.chipStroke = null; o.activePen = null; o.texts.Clear(); }

    Pen? line, chipStroke;
    readonly Dictionary<(string, Brush), FormattedText> texts = new();
    Pen Line => line ??= Frozen(new Pen(LineBrush, 1.3) { LineJoin = PenLineJoin.Round });
    Pen ChipStroke => chipStroke ??= Frozen(new Pen(LineBrush, 1.5));
    Pen? activePen;
    Pen ActivePen => activePen ??= Frozen(new Pen(ActiveBrush, 1.8) { LineJoin = PenLineJoin.Round });
    static readonly Pen MacroPen = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0x3B, 0x45)), 1.8) { LineJoin = PenLineJoin.Round });
    static readonly Brush MacroFill = Frozen(new SolidColorBrush(Color.FromRgb(0xFF, 0x3B, 0x45)));
    static readonly Brush MacroHalo = Frozen(new RadialGradientBrush(Color.FromArgb(0x80, 0xFF, 0x3B, 0x45), Color.FromArgb(0, 0xFF, 0x3B, 0x45)));
    static readonly Typeface Face = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static T Frozen<T>(T f) where T : Freezable { if (f.CanFreeze) f.Freeze(); return f; }

    public CalloutLayer() { IsHitTestVisible = false; }

    static void OnMonitorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var o = (CalloutLayer)d;
        if (e.OldValue is InputMonitorViewModel old) old.Changed -= o.OnChanged;
        if (e.NewValue is InputMonitorViewModel m) m.Changed += o.OnChanged;
        o.InvalidateVisual();
    }

    // Repaint only when a callout lights up or goes dark (not on every stick wobble).
    long lastKey = -1;
    void OnChanged(object? s, EventArgs e)
    {
        var m = Monitor;
        long key = 1;
        if (m is not null)
            foreach (var c in StageLayout.Callouts) key = key * 3 + (c.Active(m) is Color col ? (col == Colors.White ? 1 : 2) : 0);
        if (key == lastKey) return;
        lastKey = key;
        InvalidateVisual();
    }

    FormattedText Text(string label, Brush brush, double dpi)
    {
        if (!texts.TryGetValue((label, brush), out var ft))
            texts[(label, brush)] = ft = new FormattedText(label, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, Face, label.Length > 2 ? 10.5 : 14, brush, dpi);
        return ft;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var m = Monitor;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        var lineBrush = LineBrush;
        foreach (var c in StageLayout.Callouts)
        {
            Color? on = m is null ? null : c.Active(m);
            if (Leaders)
            {
                var pen = on is Color lc ? (lc == Colors.White ? ActivePen : MacroPen) : Line;
                for (int i = 1; i < c.Path.Length; i++) dc.DrawLine(pen, c.Path[i - 1], c.Path[i]);
                continue;
            }
            var end = c.Path[^1];
            bool stick = c.Label is "LS" or "RS";
            if (on is Color col)
            {
                bool physical = col == Colors.White;
                var fill = physical ? ActiveBrush : MacroFill;
                dc.DrawEllipse(physical ? null : MacroHalo, null, c.Chip, 34, 34);
                dc.DrawEllipse(fill, null, c.Chip, 20, 20);
                if (!stick) dc.DrawEllipse(fill, null, end, 4.5, 4.5);
            }
            else
            {
                dc.DrawEllipse(ChipBrush, ChipStroke, c.Chip, 20, 20);
                if (!stick) dc.DrawEllipse(lineBrush, null, end, 3.2, 3.2);
            }
            var textBrush = on is Color tc ? (tc == Colors.White ? ChipBrush : Brushes.White) : TextBrush;
            var ft = Text(c.Label, textBrush, dpi);
            dc.DrawText(ft, new Point(c.Chip.X - ft.Width / 2, c.Chip.Y - ft.Height / 2));
        }
    }
}
