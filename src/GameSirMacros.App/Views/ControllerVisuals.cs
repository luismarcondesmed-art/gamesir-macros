using System;
using System.Globalization;
using System.Windows;
using System.Windows.Media;
using GameSirMacros.App.ViewModels;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.Views;

/// <summary>
/// Geometry of the G7 Pro front view, in the coordinate space of the GameSir Nexus "FullCover"
/// artwork (862×585). Shared by the live overlay and the vector fallback so both line up.
/// </summary>
public static class G7Layout
{
    public const double Width = 862, Height = 585;
    public static readonly Point Y = new(652, 113), X = new(594, 172), B = new(710, 172), A = new(652, 230);
    public const double FaceR = 29;
    public static readonly Point LeftStick = new(211, 170), RightStick = new(541, 302), DPad = new(315, 308);
    public const double StickR = 62, DPadR = 64;
    public static readonly Point View = new(327, 97), Menu = new(532, 97), Xbox = new(431, 122), Share = new(431, 193), M = new(431, 369);
    public const double SmallR = 16, XboxR = 32;

    public static readonly Geometry LeftBumper = Geometry.Parse("M 122,56 C 126,26 146,10 196,8 L 296,6 C 312,8 314,30 308,44 L 172,50 C 146,52 130,54 122,56 Z");
    public static readonly Geometry RightBumper = Geometry.Parse("M 740,56 C 736,26 716,10 666,8 L 566,6 C 550,8 548,30 554,44 L 690,50 C 716,52 732,54 740,56 Z");
    public static readonly Geometry Body = Geometry.Parse(
        "M 120,62 C 200,34 330,32 431,32 C 532,32 662,34 742,62 C 790,82 802,112 814,152 C 842,262 862,402 860,482 " +
        "C 858,560 800,592 745,572 C 700,554 660,482 620,452 C 590,432 560,427 520,427 L 342,427 C 302,427 272,432 242,452 " +
        "C 202,482 162,554 117,572 C 62,592 4,560 2,482 C 0,402 20,262 48,152 C 60,112 72,82 120,62 Z");
    public static readonly Geometry LeftGrip = Geometry.Parse(
        "M 104,96 C 150,180 222,330 262,427 L 242,452 C 202,482 162,554 117,572 C 62,592 4,560 2,482 C 0,402 20,262 48,152 C 60,120 80,102 104,96 Z");
    public static readonly Geometry RightGrip = Geometry.Parse(
        "M 758,96 C 712,180 640,330 600,427 L 620,452 C 660,482 700,554 745,572 C 800,592 858,560 860,482 C 862,402 842,262 814,152 C 802,120 782,102 758,96 Z");

    /// <summary>Where each back paddle sits (behind the grips), for markers and leader lines.</summary>
    public static Point Paddle(BackButton b) => b switch
    {
        BackButton.L4 => new(158, 420),
        BackButton.L5 => new(186, 488),
        BackButton.R4 => new(704, 420),
        _ => new(676, 488),
    };
}

/// <summary>Carefully drawn G7 Pro (red gradient faceplate), used when the Nexus artwork isn't available.</summary>
public sealed class VectorController : FrameworkElement
{
    static readonly Brush Dark = Frozen(new SolidColorBrush(Color.FromRgb(0x16, 0x16, 0x16)));
    static readonly Brush Grip = Frozen(new SolidColorBrush(Color.FromRgb(0x12, 0x12, 0x12)));
    static readonly Brush Bumper = Frozen(new SolidColorBrush(Color.FromRgb(0x4A, 0x4A, 0x4A)));
    static readonly Brush Ring = Frozen(new SolidColorBrush(Color.FromRgb(0x0B, 0x0B, 0x0B)));
    static readonly Brush Cap = Frozen(new SolidColorBrush(Color.FromRgb(0x1E, 0x1E, 0x1E)));
    static readonly Brush DPadFill = Frozen(new SolidColorBrush(Color.FromRgb(0x46, 0x46, 0x46)));
    static readonly Brush FaceFill = Frozen(new SolidColorBrush(Color.FromArgb(0xCC, 0x30, 0x30, 0x30)));
    static readonly Brush Letter = Frozen(new SolidColorBrush(Color.FromRgb(0x5A, 0x5A, 0x5A)));
    static readonly Brush Gloss = Frozen(new LinearGradientBrush(Color.FromArgb(0x38, 0xFF, 0xFF, 0xFF), Color.FromArgb(0x00, 0xFF, 0xFF, 0xFF), 90));
    static readonly Pen Rim = Frozen(new Pen(new LinearGradientBrush(Color.FromArgb(0x90, 0xFF, 0x8A, 0x8F), Color.FromArgb(0x10, 0xFF, 0xFF, 0xFF), 90), 2.5));
    static readonly Brush CapTop = Frozen(new RadialGradientBrush(Color.FromRgb(0x34, 0x34, 0x34), Color.FromRgb(0x14, 0x14, 0x14)) { GradientOrigin = new Point(0.4, 0.3) });
    static Brush LetterOf(string t) => Frozen(new SolidColorBrush(t switch
    {
        "A" => Color.FromRgb(0x5C, 0xB8, 0x5C), "B" => Color.FromRgb(0xE0, 0x4A, 0x4A), "X" => Color.FromRgb(0x4A, 0x8F, 0xE0), _ => Color.FromRgb(0xE8, 0xC2, 0x3A),
    }));
    static readonly Pen Edge = Frozen(new Pen(new SolidColorBrush(Color.FromRgb(0x3A, 0x3A, 0x3A)), 1.5));
    static readonly Pen Thin = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x60, 0x80, 0x80, 0x80)), 1.2));
    static readonly Brush Face = Frozen(new LinearGradientBrush(new GradientStopCollection
    {
        new(Color.FromRgb(0xD6, 0x23, 0x2B), 0.0),
        new(Color.FromRgb(0x9A, 0x1A, 0x20), 0.35),
        new(Color.FromRgb(0x3A, 0x12, 0x14), 0.75),
        new(Color.FromRgb(0x16, 0x16, 0x16), 1.0),
    }, new Point(0, 0.05), new Point(0, 0.55)));

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    protected override Size MeasureOverride(Size available) => new(G7Layout.Width, G7Layout.Height);

    protected override void OnRender(DrawingContext dc)
    {
        double sx = ActualWidth / G7Layout.Width, sy = ActualHeight / G7Layout.Height;
        dc.PushTransform(new ScaleTransform(sx, sy));
        dc.DrawGeometry(Bumper, Edge, G7Layout.LeftBumper);
        dc.DrawGeometry(Bumper, Edge, G7Layout.RightBumper);
        dc.DrawGeometry(Face, Edge, G7Layout.Body);
        // soft top highlight and a lit rim: reads as a curved shell instead of a flat shape
        dc.PushClip(G7Layout.Body);
        dc.DrawEllipse(Gloss, null, new Point(431, 40), 360, 120);
        dc.Pop();
        dc.DrawGeometry(null, Rim, G7Layout.Body);
        dc.DrawGeometry(Grip, null, G7Layout.LeftGrip);
        dc.DrawGeometry(Grip, null, G7Layout.RightGrip);

        foreach (var c in new[] { G7Layout.LeftStick, G7Layout.RightStick })
        {
            dc.DrawEllipse(Ring, Thin, c, G7Layout.StickR + 6, G7Layout.StickR + 6);
            dc.DrawEllipse(CapTop, Edge, c, G7Layout.StickR - 12, G7Layout.StickR - 12);
            dc.DrawEllipse(null, Thin, c, 30, 30);
        }
        dc.DrawEllipse(Ring, null, G7Layout.DPad, G7Layout.DPadR + 4, G7Layout.DPadR + 4);
        dc.DrawEllipse(DPadFill, Edge, G7Layout.DPad, G7Layout.DPadR - 2, G7Layout.DPadR - 2);
        foreach (var (dx, dy) in new[] { (0, -48), (0, 48), (-48, 0), (48, 0) })
            dc.DrawEllipse(null, Thin, new Point(G7Layout.DPad.X + dx, G7Layout.DPad.Y + dy), 3, 3);

        void FaceButton(Point p, string t)
        {
            dc.DrawEllipse(FaceFill, Thin, p, G7Layout.FaceR, G7Layout.FaceR);
            var ft = new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Black"), 30, LetterOf(t), 1.0);
            dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
        }
        FaceButton(G7Layout.Y, "Y"); FaceButton(G7Layout.X, "X"); FaceButton(G7Layout.B, "B"); FaceButton(G7Layout.A, "A");

        dc.DrawEllipse(Brushes.White, new Pen(Brushes.Black, 4), G7Layout.Xbox, G7Layout.XboxR, G7Layout.XboxR);
        dc.DrawEllipse(Brushes.Black, null, G7Layout.Xbox, 16, 16);
        dc.DrawEllipse(Ring, null, G7Layout.View, G7Layout.SmallR, G7Layout.SmallR);
        dc.DrawEllipse(Ring, null, G7Layout.Menu, G7Layout.SmallR, G7Layout.SmallR);
        dc.DrawRoundedRectangle(Ring, null, new Rect(G7Layout.Share.X - 23, G7Layout.Share.Y - 11, 46, 22), 11, 11);
        dc.DrawRoundedRectangle(Ring, null, new Rect(G7Layout.M.X - 23, G7Layout.M.Y - 11, 46, 22), 11, 11);
        var logo = new FormattedText("GAMESIR", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Black"), 22, Letter, 1.0);
        dc.DrawText(logo, new Point(431 - logo.Width / 2, 392));
        dc.Pop();
    }
}

/// <summary>
/// Draws the live state on top of the controller artwork: buttons light up white when pressed on
/// the controller and red when sent by a macro; sticks show their position; triggers show fill.
/// </summary>
public sealed class LiveOverlay : FrameworkElement
{
    public static readonly DependencyProperty MonitorProperty = DependencyProperty.Register(
        nameof(Monitor), typeof(InputMonitorViewModel), typeof(LiveOverlay), new PropertyMetadata(null, OnMonitorChanged));

    public InputMonitorViewModel? Monitor
    {
        get => (InputMonitorViewModel?)GetValue(MonitorProperty);
        set => SetValue(MonitorProperty, value);
    }

    static readonly Color Physical = Colors.White;
    static readonly Color Macro = Color.FromRgb(0xFF, 0x3B, 0x45);
    static readonly Brush Track = Frozen(new SolidColorBrush(Color.FromArgb(0xFF, 0x26, 0x26, 0x26)));
    static readonly Brush Label = Frozen(new SolidColorBrush(Color.FromRgb(0x8A, 0x8A, 0x8A)));
    static readonly Pen StickLine = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0x90, 0xFF, 0xFF, 0xFF)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static readonly Pen StickLineMacro = Frozen(new Pen(new SolidColorBrush(Color.FromArgb(0xC0, 0xFF, 0x3B, 0x45)), 3) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    static void OnMonitorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var o = (LiveOverlay)d;
        if (e.OldValue is InputMonitorViewModel old) old.Changed -= o.OnChanged;
        if (e.NewValue is InputMonitorViewModel m) m.Changed += o.OnChanged;
        o.InvalidateVisual();
    }

    public LiveOverlay() { IsHitTestVisible = false; }

    void OnChanged(object? sender, EventArgs e) => InvalidateVisual();

    protected override Size MeasureOverride(Size available) => new(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        var m = Monitor;
        if (m is null || ActualWidth <= 0) return;
        double sx = ActualWidth / G7Layout.Width, sy = ActualHeight / G7Layout.Height;
        dc.PushTransform(new ScaleTransform(sx, sy));

        var o = m.Output;
        Color? Tint(PadButtons b)
        {
            if ((o.Buttons & b) == 0) return null;
            return (m.MacroButtons & b) != 0 && (m.Physical.Buttons & b) == 0 ? Macro : Physical;
        }

        Glow(dc, G7Layout.A, G7Layout.FaceR, Tint(PadButtons.A));
        Glow(dc, G7Layout.B, G7Layout.FaceR, Tint(PadButtons.B));
        Glow(dc, G7Layout.X, G7Layout.FaceR, Tint(PadButtons.X));
        Glow(dc, G7Layout.Y, G7Layout.FaceR, Tint(PadButtons.Y));
        Glow(dc, G7Layout.View, G7Layout.SmallR, Tint(PadButtons.Back));
        Glow(dc, G7Layout.Menu, G7Layout.SmallR, Tint(PadButtons.Start));
        Glow(dc, G7Layout.Xbox, G7Layout.XboxR, Tint(PadButtons.Guide));

        // bumpers
        if (Tint(PadButtons.LeftShoulder) is Color lb) dc.DrawGeometry(Fill(lb, 0.55), Stroke(lb, 3), G7Layout.LeftBumper);
        if (Tint(PadButtons.RightShoulder) is Color rb) dc.DrawGeometry(Fill(rb, 0.55), Stroke(rb, 3), G7Layout.RightBumper);

        // d-pad
        var d = G7Layout.DPad;
        DPadArrow(dc, d, 0, -1, Tint(PadButtons.DPadUp));
        DPadArrow(dc, d, 0, 1, Tint(PadButtons.DPadDown));
        DPadArrow(dc, d, -1, 0, Tint(PadButtons.DPadLeft));
        DPadArrow(dc, d, 1, 0, Tint(PadButtons.DPadRight));

        // sticks
        Stick(dc, G7Layout.LeftStick, o.LeftX, o.LeftY, Tint(PadButtons.LeftThumb), m.MacroAxes[(int)PadAxis.LeftX] || m.MacroAxes[(int)PadAxis.LeftY]);
        Stick(dc, G7Layout.RightStick, o.RightX, o.RightY, Tint(PadButtons.RightThumb), m.MacroAxes[(int)PadAxis.RightX] || m.MacroAxes[(int)PadAxis.RightY]);

        // triggers (above the bumpers)
        Trigger(dc, new Rect(150, -34, 150, 12), o.LeftTrigger, m.MacroAxes[(int)PadAxis.LeftTrigger], "LT", left: true);
        Trigger(dc, new Rect(562, -34, 150, 12), o.RightTrigger, m.MacroAxes[(int)PadAxis.RightTrigger], "RT", left: false);
        dc.Pop();
    }

    static Brush Fill(Color c, double a) => new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B));
    static Pen Stroke(Color c, double w) => new(new SolidColorBrush(c), w);

    static void Glow(DrawingContext dc, Point p, double r, Color? tint)
    {
        if (tint is not Color c) return;
        var halo = new RadialGradientBrush(Color.FromArgb(0x90, c.R, c.G, c.B), Color.FromArgb(0, c.R, c.G, c.B));
        dc.DrawEllipse(halo, null, p, r * 1.9, r * 1.9);
        dc.DrawEllipse(Fill(c, 0.45), Stroke(c, 3), p, r, r);
    }

    static void DPadArrow(DrawingContext dc, Point c, int dx, int dy, Color? tint)
    {
        if (tint is not Color col) return;
        var tip = new Point(c.X + dx * 54, c.Y + dy * 54);
        var b1 = new Point(c.X + dx * 26 - dy * 18, c.Y + dy * 26 - dx * 18);
        var b2 = new Point(c.X + dx * 26 + dy * 18, c.Y + dy * 26 + dx * 18);
        var g = new StreamGeometry();
        using (var ctx = g.Open()) { ctx.BeginFigure(tip, true, true); ctx.LineTo(b1, true, true); ctx.LineTo(b2, true, true); }
        var halo = new RadialGradientBrush(Color.FromArgb(0x80, col.R, col.G, col.B), Color.FromArgb(0, col.R, col.G, col.B));
        dc.DrawEllipse(halo, null, new Point(c.X + dx * 40, c.Y + dy * 40), 34, 34);
        dc.DrawGeometry(Fill(col, 0.9), new Pen(new SolidColorBrush(col), 4) { LineJoin = PenLineJoin.Round }, g);
    }

    static void Stick(DrawingContext dc, Point c, short x, short y, Color? click, bool macro)
    {
        if (click is Color cc)
        {
            var halo = new RadialGradientBrush(Color.FromArgb(0x70, cc.R, cc.G, cc.B), Color.FromArgb(0, cc.R, cc.G, cc.B));
            dc.DrawEllipse(halo, null, c, G7Layout.StickR * 1.5, G7Layout.StickR * 1.5);
            dc.DrawEllipse(null, Stroke(cc, 4), c, G7Layout.StickR, G7Layout.StickR);
        }
        double fx = x / 32767.0, fy = -y / 32767.0;
        double reach = G7Layout.StickR * 0.62;
        var p = new Point(c.X + fx * reach, c.Y + fy * reach);
        bool moved = Math.Abs(fx) > 0.08 || Math.Abs(fy) > 0.08;
        var col = macro ? Macro : Physical;
        if (moved) dc.DrawLine(macro ? StickLineMacro : StickLine, c, p);
        dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(moved ? (byte)0xFF : (byte)0x70, col.R, col.G, col.B)), new Pen(Brushes.Black, 2), p, 9, 9);
    }

    static void Trigger(DrawingContext dc, Rect r, byte value, bool macro, string name, bool left)
    {
        dc.DrawRoundedRectangle(Track, null, r, 6, 6);
        if (value > 0)
        {
            var w = r.Width * value / 255.0;
            var fill = new Rect(left ? r.Right - w : r.Left, r.Top, w, r.Height);
            dc.DrawRoundedRectangle(new SolidColorBrush(macro ? Macro : Physical), null, fill, 6, 6);
        }
        var ft = new FormattedText(name, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 18, Label, 1.0);
        dc.DrawText(ft, new Point(left ? r.Left - ft.Width - 10 : r.Right + 10, r.Top + r.Height / 2 - ft.Height / 2));
    }
}
