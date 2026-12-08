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

/// <summary>
/// The G7 Pro (red gradient faceplate) drawn by the app: sharp at any DPI and scale, the same on every PC
/// (no dependency on the Nexus artwork). Drawn once; WPF keeps the drawing, so it costs nothing per frame.
/// </summary>
public sealed class VectorController : FrameworkElement
{
    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    static SolidColorBrush Solid(uint argb) => Frozen(new SolidColorBrush(C(argb)));
    static Pen P(uint argb, double w) => Frozen(new Pen(new SolidColorBrush(C(argb)), w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static LinearGradientBrush Linear(double angle, params (uint c, double at)[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        if (angle != 90) { g.StartPoint = new Point(0, 0.5); g.EndPoint = new Point(1, 0.5); }
        foreach (var (c, at) in stops) g.GradientStops.Add(new GradientStop(C(c), at));
        return Frozen(g);
    }
    static RadialGradientBrush Radial(double ox, double oy, params (uint c, double at)[] stops)
    {
        var g = new RadialGradientBrush { GradientOrigin = new Point(ox, oy) };
        foreach (var (c, at) in stops) g.GradientStops.Add(new GradientStop(C(c), at));
        return Frozen(g);
    }

    // shell
    static readonly Brush Face = Linear(90, (0xFFE0313A, 0.0), (0xFFB01E26, 0.22), (0xFF6E1419, 0.48), (0xFF2A0F11, 0.70), (0xFF141414, 0.86));
    static readonly Brush Gloss = Radial(0.5, 0.2, (0x40FFFFFF, 0), (0x14FFFFFF, 0.55), (0x00FFFFFF, 1));
    static readonly Pen Rim = Frozen(new Pen(Linear(90, (0xB0FF7A82, 0), (0x30FF5A62, 0.3), (0x10FFFFFF, 1)), 2.2));
    static readonly Pen Outline = P(0xFF0A0A0A, 2.4);
    static readonly Brush GripFill = Linear(90, (0xFF1E1E1E, 0), (0xFF141414, 0.5), (0xFF0C0C0C, 1));
    static readonly Pen GripEdge = P(0x2EFFFFFF, 1.4);
    static readonly Brush BumperFill = Linear(90, (0xFF5C5C5C, 0), (0xFF3A3A3A, 0.55), (0xFF262626, 1));
    static readonly Pen BumperEdge = P(0xFF151515, 1.6);
    static readonly Pen BumperShine = P(0x50FFFFFF, 1.6);
    // controls
    static readonly Brush Well = Radial(0.5, 0.5, (0xFF030303, 0), (0xFF0B0B0B, 0.78), (0xFF202020, 1));
    static readonly Pen WellEdge = P(0xFF2C2C2C, 1.4);
    static readonly Brush StickCap = Radial(0.38, 0.3, (0xFF464646, 0), (0xFF262626, 0.55), (0xFF121212, 1));
    static readonly Pen StickCapEdge = P(0xFF4E4E4E, 1.3);
    static readonly Brush StickDish = Radial(0.55, 0.62, (0xFF0E0E0E, 0), (0xFF1C1C1C, 0.75), (0xFF2E2E2E, 1));
    static readonly Pen StickGrip = Frozen(new Pen(new SolidColorBrush(C(0x55000000)), 4) { DashStyle = new DashStyle(new double[] { 0.35, 0.9 }, 0), DashCap = PenLineCap.Round });
    static readonly Brush DPadFill = Linear(90, (0xFF3E3E3E, 0), (0xFF2A2A2A, 0.5), (0xFF1C1C1C, 1));
    static readonly Pen DPadEdge = P(0xFF4C4C4C, 1.2);
    static readonly Brush DPadArrow = Solid(0xFF6C6C6C);
    static readonly Brush CapFill = Radial(0.36, 0.28, (0xFF3A3A3A, 0), (0xFF1A1A1A, 0.55), (0xFF080808, 1));
    static readonly Brush Shine = Radial(0.5, 0.5, (0x48FFFFFF, 0), (0x00FFFFFF, 1));
    static readonly Brush CapShadow = Radial(0.5, 0.5, (0xB0000000, 0.6), (0x00000000, 1));
    static readonly Brush SmallFill = Radial(0.38, 0.3, (0xFF2E2E2E, 0), (0xFF0E0E0E, 1));
    static readonly Pen SmallEdge = P(0xFF3A3A3A, 1.2);
    static readonly Pen Icon = P(0xFFC8C8C8, 2);
    static readonly Brush IconFill = Solid(0xFFC8C8C8);
    static readonly Brush HomeFill = Radial(0.36, 0.3, (0xFF3C3C3C, 0), (0xFF161616, 0.6), (0xFF050505, 1));
    static readonly Pen HomeEdge = P(0xFFB8B8B8, 2.2);
    static readonly Brush HomeGlow = Radial(0.5, 0.5, (0x00FFFFFF, 0.72), (0x50FFFFFF, 0.84), (0x00FFFFFF, 1));
    static readonly Brush HomeLogo = Linear(90, (0xFFF4F4F4, 0), (0xFFC9C9C9, 1));
    /// <summary>The Xbox mark: a sphere with an X carved out by two curved strokes.</summary>
    public static readonly Geometry XboxMark = BuildXboxMark(G7Layout.Xbox, 20);
    static Geometry BuildXboxMark(Point c, double r)
    {
        var sphere = new EllipseGeometry(c, r, r);
        // each arm of the X is a curved stroke through the centre, bowing outwards like the console logo
        Geometry Arm(double sx)
        {
            var g = new StreamGeometry();
            using (var ctx = g.Open())
            {
                double a = r * 1.1;
                ctx.BeginFigure(new Point(c.X - sx * a, c.Y - a), false, false);
                ctx.QuadraticBezierTo(new Point(c.X + sx * r * 0.3, c.Y - r * 0.3), new Point(c.X + sx * a, c.Y + a), true, false);
            }
            return g.GetWidenedPathGeometry(new Pen(Brushes.Black, r * 0.34) { StartLineCap = PenLineCap.Flat, EndLineCap = PenLineCap.Flat });
        }
        var x = new CombinedGeometry(GeometryCombineMode.Union, Arm(1), Arm(-1));
        var mark = new CombinedGeometry(GeometryCombineMode.Exclude, sphere, x).GetFlattenedPathGeometry();
        mark.Freeze();
        return mark;
    }
    static readonly Brush Logo = Solid(0xFF5E5E5E);

    static Color LetterColor(string t) => t switch
    {
        "A" => C(0xFF6CCB5F), "B" => C(0xFFF0514F), "X" => C(0xFF4A9BF2), _ => C(0xFFF5C83B),
    };

    static readonly Geometry DPadCross = BuildCross();
    static Geometry BuildCross()
    {
        var c = G7Layout.DPad;
        const double arm = 50, half = 19;
        var v = new RectangleGeometry(new Rect(c.X - half, c.Y - arm, half * 2, arm * 2), 7, 7);
        var h = new RectangleGeometry(new Rect(c.X - arm, c.Y - half, arm * 2, half * 2), 7, 7);
        var g = new CombinedGeometry(GeometryCombineMode.Union, v, h).GetFlattenedPathGeometry();
        g.Freeze();
        return g;
    }

    static readonly Typeface LetterFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Typeface LogoFace = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);

    /// <summary>Only the shell and the recesses (no caps, buttons or sticks): the face printed on the 3D model.</summary>
    public bool ShellOnly { get; init; }

    protected override Size MeasureOverride(Size available) => new(
        double.IsInfinity(available.Width) ? G7Layout.Width : available.Width,
        double.IsInfinity(available.Height) ? G7Layout.Height : available.Height);

    protected override void OnRender(DrawingContext dc)
    {
        double sx = ActualWidth / G7Layout.Width, sy = ActualHeight / G7Layout.Height;
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.PushTransform(new ScaleTransform(sx, sy));

        // bumpers (behind the shell)
        foreach (var g in new[] { G7Layout.LeftBumper, G7Layout.RightBumper })
        {
            dc.DrawGeometry(BumperFill, BumperEdge, g);
            dc.PushClip(g);
            dc.DrawGeometry(null, BumperShine, g);
            dc.Pop();
        }

        // shell: faceplate gradient, soft top gloss, lit rim, matte grips
        dc.DrawGeometry(Face, Outline, G7Layout.Body);
        dc.PushClip(G7Layout.Body);
        dc.DrawEllipse(Gloss, null, new Point(431, 70), 420, 170);
        dc.DrawGeometry(GripFill, null, G7Layout.LeftGrip);
        dc.DrawGeometry(GripFill, null, G7Layout.RightGrip);
        dc.DrawGeometry(null, GripEdge, G7Layout.LeftGrip);
        dc.DrawGeometry(null, GripEdge, G7Layout.RightGrip);
        dc.Pop();
        dc.DrawGeometry(null, Rim, G7Layout.Body);

        // thumbsticks: recessed well, cap with knurled edge and concave top
        foreach (var c in new[] { G7Layout.LeftStick, G7Layout.RightStick })
        {
            dc.DrawEllipse(Well, WellEdge, c, G7Layout.StickR + 6, G7Layout.StickR + 6);
            if (ShellOnly) continue;
            dc.DrawEllipse(CapShadow, null, new Point(c.X, c.Y + 6), G7Layout.StickR - 4, G7Layout.StickR - 4);
            dc.DrawEllipse(StickCap, StickCapEdge, c, G7Layout.StickR - 10, G7Layout.StickR - 10);
            dc.DrawEllipse(null, StickGrip, c, G7Layout.StickR - 15, G7Layout.StickR - 15);
            dc.DrawEllipse(StickDish, null, c, 31, 31);
            dc.DrawEllipse(Shine, null, new Point(c.X - 14, c.Y - 18), 20, 12);
        }

        // d-pad: cross on a round plate, with embossed arrows
        var d = G7Layout.DPad;
        dc.DrawEllipse(Well, WellEdge, d, G7Layout.DPadR + 2, G7Layout.DPadR + 2);
        if (ShellOnly)
        {
            var logo0 = new FormattedText("GAMESIR", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LogoFace, 20, Logo, dpi);
            dc.DrawText(logo0, new Point(431 - logo0.Width / 2, 394));
            dc.Pop();
            return;
        }
        dc.PushTransform(new TranslateTransform(0, 4));
        dc.DrawGeometry(CapShadow, null, DPadCross);
        dc.Pop();
        dc.DrawGeometry(DPadFill, DPadEdge, DPadCross);
        dc.DrawEllipse(Shine, null, new Point(d.X - 8, d.Y - 22), 18, 26);
        foreach (var (dx, dy) in new[] { (0, -1), (0, 1), (-1, 0), (1, 0) })
        {
            var tip = new Point(d.X + dx * 40, d.Y + dy * 40);
            var b1 = new Point(d.X + dx * 30 - dy * 7, d.Y + dy * 30 - dx * 7);
            var b2 = new Point(d.X + dx * 30 + dy * 7, d.Y + dy * 30 + dx * 7);
            var tri = new StreamGeometry();
            using (var ctx = tri.Open()) { ctx.BeginFigure(tip, true, true); ctx.LineTo(b1, true, false); ctx.LineTo(b2, true, false); }
            tri.Freeze();
            dc.DrawGeometry(DPadArrow, null, tri);
        }
        dc.DrawEllipse(Well, null, d, 8, 8);

        // face buttons: glossy black caps, coloured letters and a faint coloured rim
        void FaceButton(Point p, string t)
        {
            var col = LetterColor(t);
            dc.DrawEllipse(CapShadow, null, new Point(p.X, p.Y + 4), G7Layout.FaceR + 5, G7Layout.FaceR + 5);
            dc.DrawEllipse(CapFill, new Pen(new SolidColorBrush(Color.FromArgb(0x80, col.R, col.G, col.B)), 1.6), p, G7Layout.FaceR, G7Layout.FaceR);
            var ft = new FormattedText(t, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LetterFace, 28, new SolidColorBrush(Color.FromArgb(0xE6, col.R, col.G, col.B)), dpi);
            dc.DrawText(ft, new Point(p.X - ft.Width / 2, p.Y - ft.Height / 2));
            dc.DrawEllipse(Shine, null, new Point(p.X - 7, p.Y - 13), 15, 8);
        }
        FaceButton(G7Layout.Y, "Y"); FaceButton(G7Layout.X, "X"); FaceButton(G7Layout.B, "B"); FaceButton(G7Layout.A, "A");

        // Xbox (guide) button: glossy black cap, backlit ring and the sphere-and-X mark
        var h = G7Layout.Xbox;
        dc.DrawEllipse(CapShadow, null, new Point(h.X, h.Y + 4), G7Layout.XboxR + 7, G7Layout.XboxR + 7);
        dc.DrawEllipse(HomeGlow, null, h, G7Layout.XboxR + 9, G7Layout.XboxR + 9);
        dc.DrawEllipse(HomeFill, HomeEdge, h, G7Layout.XboxR, G7Layout.XboxR);
        dc.DrawGeometry(HomeLogo, null, XboxMark);
        dc.DrawEllipse(Shine, null, new Point(h.X - 10, h.Y - 16), 15, 8);

        // View · Menu · Share · M
        void Small(Point p) { dc.DrawEllipse(CapShadow, null, new Point(p.X, p.Y + 3), G7Layout.SmallR + 4, G7Layout.SmallR + 4); dc.DrawEllipse(SmallFill, SmallEdge, p, G7Layout.SmallR, G7Layout.SmallR); }
        var v = G7Layout.View; Small(v);
        dc.DrawRoundedRectangle(null, Icon, new Rect(v.X - 7, v.Y - 5, 9, 7), 1.5, 1.5);
        dc.DrawRoundedRectangle(null, Icon, new Rect(v.X - 2, v.Y - 1, 9, 7), 1.5, 1.5);
        var mn = G7Layout.Menu; Small(mn);
        for (int i = -1; i <= 1; i++) dc.DrawLine(Icon, new Point(mn.X - 6, mn.Y + i * 5), new Point(mn.X + 6, mn.Y + i * 5));
        void Pill(Point p) { dc.DrawRoundedRectangle(SmallFill, SmallEdge, new Rect(p.X - 22, p.Y - 10, 44, 20), 10, 10); }
        var sh = G7Layout.Share; Pill(sh);
        dc.DrawLine(Icon, new Point(sh.X, sh.Y + 5), new Point(sh.X, sh.Y - 5));
        dc.DrawLine(Icon, new Point(sh.X - 4.5, sh.Y - 1), new Point(sh.X, sh.Y - 5.5));
        dc.DrawLine(Icon, new Point(sh.X + 4.5, sh.Y - 1), new Point(sh.X, sh.Y - 5.5));
        var m = G7Layout.M; Pill(m);
        var mt = new FormattedText("M", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LetterFace, 13, IconFill, dpi);
        dc.DrawText(mt, new Point(m.X - mt.Width / 2, m.Y - mt.Height / 2));

        var logo = new FormattedText("GAMESIR", CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LogoFace, 20, Logo, dpi) { };
        logo.SetFontStretch(FontStretches.Normal);
        dc.DrawText(logo, new Point(431 - logo.Width / 2, 394));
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

    // Redraw only when something visible changed: resting stick jitter used to repaint the stage ~60x/s.
    (ushort, ushort, ushort, int, int, int)? lastKey;
    void OnChanged(object? sender, EventArgs e)
    {
        var key = Key(Monitor);
        if (key == lastKey) return;
        lastKey = key;
        InvalidateVisual();
    }

    /// <summary>Everything this layer draws: buttons, macro bits, macro axes, sticks (64 steps per axis), triggers.</summary>
    static (ushort, ushort, ushort, int, int, int) Key(InputMonitorViewModel? m)
    {
        if (m is null) return default;
        var o = m.Output;
        int axes = 0;
        for (int i = 0; i < 6; i++) if (m.MacroAxes[i]) axes |= 1 << i;
        static int Q(short v) => (v + 32768) >> 10;
        int sticks = Q(o.LeftX) | Q(o.LeftY) << 6 | Q(o.RightX) << 12 | Q(o.RightY) << 18;
        int trig = o.LeftTrigger >> 3 | (o.RightTrigger >> 3) << 5;
        return ((ushort)o.Buttons, (ushort)m.MacroButtons, (ushort)m.Physical.Buttons, axes, sticks, trig);
    }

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

/// <summary>
/// Geometry of the G7 Pro seen from behind, in the same 862×585 space as the front. Seen from the back the sides swap:
/// the right trigger, bumper and paddles are on the left of the picture.
/// </summary>
public static class G7BackLayout
{
    // L5/R5 are the "mini bumpers" on the top edge, beside the USB-C port; L4/R4 are the long paddles on the grips
    public static readonly Point R5 = new(356, 49), L5 = new(506, 49), R4 = new(246, 372), L4 = new(616, 372);
    public const double MiniW = 50, MiniH = 24;
    public static Rect Mini(Point c, double grow = 0) => new(c.X - MiniW / 2 - grow, c.Y - MiniH / 2 - grow, MiniW + 2 * grow, MiniH + 2 * grow);
    public static readonly Geometry RightTrigger = Geometry.Parse("M 150,96 C 146,58 168,26 214,20 L 280,16 C 310,16 322,40 318,70 L 306,150 C 268,156 196,150 160,140 Z");
    public static readonly Geometry LeftTrigger = Geometry.Parse("M 712,96 C 716,58 694,26 648,20 L 582,16 C 552,16 540,40 544,70 L 556,150 C 594,156 666,150 702,140 Z");
    public static readonly Geometry RightBumper = G7Layout.LeftBumper, LeftBumper = G7Layout.RightBumper;
    /// <summary>Lower paddle outline (a long blade along the grip), centred on its point.</summary>
    public static Geometry Blade(Point c, bool leftOfPicture)
    {
        var g = Geometry.Parse("M 0,-66 C 20,-66 30,-44 30,-12 C 30,30 20,66 0,68 C -20,66 -30,30 -30,-12 C -30,-44 -20,-66 0,-66 Z").Clone();
        var t = new TransformGroup();
        t.Children.Add(new RotateTransform(leftOfPicture ? 14 : -14));
        t.Children.Add(new TranslateTransform(c.X, c.Y));
        g.Transform = t;
        var flat = g.GetFlattenedPathGeometry();
        flat.Freeze();
        return flat;
    }
    public static readonly Geometry R4Blade = Blade(R4, true), L4Blade = Blade(L4, false);
}

/// <summary>The back of the G7 Pro: matte shell, triggers, bumpers and the four back buttons (L4/L5/R4/R5).</summary>
public sealed class VectorControllerBack : FrameworkElement
{
    /// <summary>Only the shell and the recesses: the back printed on the 3D model.</summary>
    public bool ShellOnly { get; init; }

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }
    static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    static Pen P(uint argb, double w) => Frozen(new Pen(new SolidColorBrush(C(argb)), w) { LineJoin = PenLineJoin.Round, StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round });
    static Brush V(params (uint c, double at)[] stops)
    {
        var g = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        foreach (var (c, at) in stops) g.GradientStops.Add(new GradientStop(C(c), at));
        return Frozen(g);
    }
    static Brush R(double ox, double oy, params (uint c, double at)[] stops)
    {
        var g = new RadialGradientBrush { GradientOrigin = new Point(ox, oy) };
        foreach (var (c, at) in stops) g.GradientStops.Add(new GradientStop(C(c), at));
        return Frozen(g);
    }

    static readonly Brush Shell = V((0xFF2E2E2E, 0), (0xFF1E1E1E, 0.35), (0xFF141414, 0.75), (0xFF0E0E0E, 1));
    static readonly Brush Sheen = R(0.5, 0.15, (0x26FFFFFF, 0), (0x08FFFFFF, 0.6), (0x00FFFFFF, 1));
    static readonly Pen Outline = P(0xFF050505, 2.4);
    static readonly Pen RimRed = Frozen(new Pen(V((0xC0E0313A, 0), (0x40B01E26, 0.25), (0x00000000, 0.5)), 3));
    static readonly Brush TriggerFill = V((0xFF4A4A4A, 0), (0xFF2E2E2E, 0.5), (0xFF1C1C1C, 1));
    static readonly Pen TriggerEdge = P(0xFF0C0C0C, 2);
    static readonly Pen TriggerRidge = P(0x22FFFFFF, 1.4);
    static readonly Brush BumperFill = V((0xFF5C5C5C, 0), (0xFF3A3A3A, 0.55), (0xFF262626, 1));
    static readonly Pen BumperEdge = P(0xFF151515, 1.6);
    static readonly Brush Pocket = R(0.5, 0.5, (0xFF020202, 0), (0xFF0A0A0A, 0.8), (0xFF1A1A1A, 1));
    static readonly Pen PocketEdge = P(0x30FFFFFF, 1.2);
    static readonly Brush Texture = Frozen(new DrawingBrush(new GeometryDrawing(new SolidColorBrush(C(0x14FFFFFF)), null, new EllipseGeometry(new Point(3, 3), 1.2, 1.2)))
    { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 9, 9), ViewportUnits = BrushMappingMode.Absolute, Viewbox = new Rect(0, 0, 6, 6), ViewboxUnits = BrushMappingMode.Absolute });
    static readonly Brush Port = Frozen(new SolidColorBrush(C(0xFF050505)));
    static readonly Pen PortEdge = P(0xFF444444, 1.4);
    static readonly Brush Label = Frozen(new SolidColorBrush(C(0xFF8C8C8C)));
    static readonly Brush Emboss = Frozen(new SolidColorBrush(C(0xFF3A3A3A)));
    static readonly Typeface Bold = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
    static readonly Typeface Black = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Black, FontStretches.Normal);

    protected override Size MeasureOverride(Size available) => new(
        double.IsInfinity(available.Width) ? G7Layout.Width : available.Width,
        double.IsInfinity(available.Height) ? G7Layout.Height : available.Height);

    protected override void OnRender(DrawingContext dc)
    {
        double dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        dc.PushTransform(new ScaleTransform(ActualWidth / G7Layout.Width, ActualHeight / G7Layout.Height));

        if (!ShellOnly) foreach (var g in new[] { G7BackLayout.RightBumper, G7BackLayout.LeftBumper }) dc.DrawGeometry(BumperFill, BumperEdge, g);

        // shell, with the red faceplate showing round the edge
        dc.DrawGeometry(Shell, Outline, G7Layout.Body);
        dc.PushClip(G7Layout.Body);
        dc.DrawGeometry(null, RimRed, G7Layout.Body);
        dc.DrawEllipse(Sheen, null, new Point(431, 90), 400, 190);
        dc.DrawGeometry(Texture, null, G7Layout.LeftGrip);
        dc.DrawGeometry(Texture, null, G7Layout.RightGrip);
        dc.Pop();

        // triggers stand out of the top edge
        if (!ShellOnly)
        foreach (var (g, x) in new[] { (G7BackLayout.RightTrigger, 234.0), (G7BackLayout.LeftTrigger, 628.0) })
        {
            dc.DrawGeometry(TriggerFill, TriggerEdge, g);
            dc.PushClip(g);
            for (int i = 0; i < 5; i++) dc.DrawLine(TriggerRidge, new Point(x - 60, 52 + i * 16), new Point(x + 60, 52 + i * 16));
            dc.Pop();
        }
        if (!ShellOnly)
        {
            Text(dc, "RT", 234, 84, 22, Label, dpi);
            Text(dc, "LT", 628, 84, 22, Label, dpi);
            Text(dc, "RB", 196, 28, 14, Label, dpi);
            Text(dc, "LB", 666, 28, 14, Label, dpi);
        }

        // USB-C port and the model mark
        dc.DrawRoundedRectangle(Port, PortEdge, new Rect(431 - 22, 40, 44, 13), 6.5, 6.5);
        Text(dc, "G7 PRO", 431, 250, 26, Emboss, dpi, Black);

        // recesses the back buttons sit in (the buttons themselves are drawn by the stage, so they can be clicked and lit)
        dc.DrawRoundedRectangle(Pocket, PocketEdge, G7BackLayout.Mini(G7BackLayout.R5, 5), 11, 11);
        dc.DrawRoundedRectangle(Pocket, PocketEdge, G7BackLayout.Mini(G7BackLayout.L5, 5), 11, 11);
        dc.PushTransform(new ScaleTransform(1.12, 1.08, G7BackLayout.R4.X, G7BackLayout.R4.Y));
        dc.DrawGeometry(Pocket, PocketEdge, G7BackLayout.R4Blade);
        dc.Pop();
        dc.PushTransform(new ScaleTransform(1.12, 1.08, G7BackLayout.L4.X, G7BackLayout.L4.Y));
        dc.DrawGeometry(Pocket, PocketEdge, G7BackLayout.L4Blade);
        dc.Pop();
        dc.Pop();
    }

    static void Text(DrawingContext dc, string s, double cx, double cy, double size, Brush b, double dpi, Typeface? face = null)
    {
        var ft = new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face ?? Bold, size, b, dpi);
        dc.DrawText(ft, new Point(cx - ft.Width / 2, cy - ft.Height / 2));
    }
}

/// <summary>Live state on the back view: triggers fill as they are pulled, bumpers light up (white = controller, red = macro).</summary>
public sealed class BackLiveOverlay : FrameworkElement
{
    public static readonly DependencyProperty MonitorProperty = DependencyProperty.Register(
        nameof(Monitor), typeof(InputMonitorViewModel), typeof(BackLiveOverlay), new PropertyMetadata(null, OnMonitorChanged));
    public InputMonitorViewModel? Monitor { get => (InputMonitorViewModel?)GetValue(MonitorProperty); set => SetValue(MonitorProperty, value); }

    static readonly Color Physical = Colors.White;
    static readonly Color Macro = Color.FromRgb(0xFF, 0x3B, 0x45);

    static void OnMonitorChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var o = (BackLiveOverlay)d;
        if (e.OldValue is InputMonitorViewModel old) old.Changed -= o.OnChanged;
        if (e.NewValue is InputMonitorViewModel m) m.Changed += o.OnChanged;
        o.InvalidateVisual();
    }

    public BackLiveOverlay() { IsHitTestVisible = false; IsVisibleChanged += (_, _) => InvalidateVisual(); }

    (int, int, int)? lastKey;
    void OnChanged(object? sender, EventArgs e)
    {
        if (!IsVisible || Monitor is not { } m) return;
        var o = m.Output;
        var key = ((int)(o.Buttons & (PadButtons.LeftShoulder | PadButtons.RightShoulder)) | (int)(m.MacroButtons & (PadButtons.LeftShoulder | PadButtons.RightShoulder)) << 16,
                   o.LeftTrigger >> 3 | (o.RightTrigger >> 3) << 5, (m.MacroAxes[(int)PadAxis.LeftTrigger] ? 1 : 0) | (m.MacroAxes[(int)PadAxis.RightTrigger] ? 2 : 0));
        if (key == lastKey) return;
        lastKey = key;
        InvalidateVisual();
    }

    protected override Size MeasureOverride(Size available) => new(0, 0);

    protected override void OnRender(DrawingContext dc)
    {
        if (Monitor is not { } m || ActualWidth <= 0) return;
        dc.PushTransform(new ScaleTransform(ActualWidth / G7Layout.Width, ActualHeight / G7Layout.Height));
        var o = m.Output;
        Color? Tint(PadButtons b) => (o.Buttons & b) == 0 ? null : (m.MacroButtons & b) != 0 && (m.Physical.Buttons & b) == 0 ? Macro : Physical;
        Bumper(dc, G7BackLayout.RightBumper, Tint(PadButtons.RightShoulder));
        Bumper(dc, G7BackLayout.LeftBumper, Tint(PadButtons.LeftShoulder));
        Trigger(dc, G7BackLayout.RightTrigger, o.RightTrigger, m.MacroAxes[(int)PadAxis.RightTrigger]);
        Trigger(dc, G7BackLayout.LeftTrigger, o.LeftTrigger, m.MacroAxes[(int)PadAxis.LeftTrigger]);
        dc.Pop();
    }

    static void Bumper(DrawingContext dc, Geometry g, Color? tint)
    {
        if (tint is not Color c) return;
        dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(0x90, c.R, c.G, c.B)), new Pen(new SolidColorBrush(c), 3), g);
    }

    /// <summary>Fills the trigger from the top (where the finger pulls) as far as it is pressed.</summary>
    static void Trigger(DrawingContext dc, Geometry g, byte value, bool macro)
    {
        if (value == 0) return;
        var c = macro ? Macro : Physical;
        var b = g.Bounds;
        double h = b.Height * value / 255.0;
        dc.PushClip(g);
        dc.DrawRectangle(new SolidColorBrush(Color.FromArgb(0xB0, c.R, c.G, c.B)), null, new Rect(b.Left, b.Top, b.Width, h));
        dc.Pop();
        dc.DrawGeometry(null, new Pen(new SolidColorBrush(c), 2.5), g);
    }
}
