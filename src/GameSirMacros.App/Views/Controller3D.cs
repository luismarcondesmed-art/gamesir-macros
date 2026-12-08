using System;
using System.Collections.Generic;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Media.Media3D;
using GameSirMacros.App.ViewModels;
using GameSirMacros.Core.Domain;

namespace GameSirMacros.App.Views;

/// <summary>
/// The G7 Pro in 3D, built by the app from its own 2D drawing (no external model or artwork): drag to turn, wheel to zoom,
/// double-click to reset; follows Frente/Trás; buttons, sticks, triggers and back buttons move with the live input.
/// WPF only redraws when something changes, so an idle view costs nothing.
/// </summary>
public sealed class Controller3D : Border
{
    public static readonly DependencyProperty MonitorProperty = DependencyProperty.Register(
        nameof(Monitor), typeof(InputMonitorViewModel), typeof(Controller3D), new PropertyMetadata(null, (d, e) => ((Controller3D)d).OnMonitor(e)));
    public InputMonitorViewModel? Monitor { get => (InputMonitorViewModel?)GetValue(MonitorProperty); set => SetValue(MonitorProperty, value); }

    public static readonly DependencyProperty ShowBackProperty = DependencyProperty.Register(
        nameof(ShowBack), typeof(bool), typeof(Controller3D), new PropertyMetadata(false, (d, e) => ((Controller3D)d).SnapTo((bool)e.NewValue ? BackYaw : FrontYaw, Tilt)));
    public bool ShowBack { get => (bool)GetValue(ShowBackProperty); set => SetValue(ShowBackProperty, value); }

    /// <summary>True when the PC draws 3D on the graphics card (tier 2). Without it the 2D view is used.</summary>
    public static bool HardwareOk => RenderCapability.Tier >> 16 >= 2;

    // art space (862×585, y down) → 3D (centred, y up); front face at +Front, back face at -Back
    const double Cx = 431, Cy = 292, Front = 22, Back = 34, Home = 1850;
    static Point3D P(double x, double y, double z) => new(x - Cx, Cy - y, z);

    readonly Viewport3D view = new() { ClipToBounds = true };
    readonly PerspectiveCamera camera = new() { Position = new Point3D(0, 0, Home), LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0), FieldOfView = 38 };
    /// <summary>Resting pose: a three-quarter view, so the depth reads at a glance.</summary>
    const double FrontYaw = -22, BackYaw = 202, Tilt = 14;
    readonly AxisAngleRotation3D yaw = new(new Vector3D(0, 1, 0), FrontYaw), pitch = new(new Vector3D(1, 0, 0), Tilt);
    readonly Model3DGroup root = new();

    // parts that move
    readonly Dictionary<PadButtons, (GeometryModel3D Model, TranslateTransform3D Push, Material Idle)> buttons = new();
    readonly Dictionary<BackButton, (GeometryModel3D[] Models, TranslateTransform3D Push)> backs = new();
    readonly Dictionary<GeometryModel3D, BackButton> clickable = new();
    readonly AxisAngleRotation3D lsX = new(new Vector3D(0, 1, 0), 0), lsY = new(new Vector3D(1, 0, 0), 0), rsX = new(new Vector3D(0, 1, 0), 0), rsY = new(new Vector3D(1, 0, 0), 0);
    readonly AxisAngleRotation3D ltRot = new(new Vector3D(1, 0, 0), 0), rtRot = new(new Vector3D(1, 0, 0), 0);
    readonly AxisAngleRotation3D dpX = new(new Vector3D(0, 1, 0), 0), dpY = new(new Vector3D(1, 0, 0), 0);
    readonly TranslateTransform3D lsPush = new(), rsPush = new();
    GeometryModel3D? ltModel, rtModel;

    static readonly Color Physical = Colors.White, Macro = Color.FromRgb(0xFF, 0x3B, 0x45);
    static readonly Material Dark = Mat(Color.FromRgb(0x1C, 0x1C, 0x1C), 0.35);
    static readonly Material Side = Mat(Color.FromRgb(0x14, 0x14, 0x14), 0.25);
    static readonly Material Rubber = Mat(Color.FromRgb(0x2A, 0x2A, 0x2A), 0.15);
    static readonly Material Blade = Mat(Color.FromRgb(0x48, 0x48, 0x48), 0.45);
    static readonly Material Grey = Mat(Color.FromRgb(0x44, 0x44, 0x44), 0.4);
    static readonly Material Bumper = Mat(Color.FromRgb(0x4A, 0x4A, 0x4A), 0.5);
    static readonly Material Enabled = Glow(Color.FromRgb(0x9A, 0x22, 0x2A), Color.FromRgb(0x30, 0x08, 0x0A));
    static readonly Material Selected = Glow(Color.FromRgb(0xE5, 0x32, 0x3B), Color.FromRgb(0x70, 0x10, 0x16));
    static readonly Material PressedWhite = Glow(Colors.White, Color.FromRgb(0xC0, 0xC0, 0xC0));
    static readonly Material PressedRed = Glow(Macro, Color.FromRgb(0xC0, 0x20, 0x28));

    static Material Mat(Color c, double shine, double power = 40)
    {
        var g = new MaterialGroup();
        g.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
        if (shine > 0) g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromScRgb(1, (float)shine, (float)shine, (float)shine)), power));
        g.Freeze();
        return g;
    }
    static Material Glow(Color c, Color emissive)
    {
        var g = new MaterialGroup();
        g.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
        g.Children.Add(new EmissiveMaterial(new SolidColorBrush(emissive)));
        g.Freeze();
        return g;
    }
    static Material Texture(ImageSource img, double shine = 0.3, double power = 50)
    {
        var g = new MaterialGroup();
        g.Children.Add(new DiffuseMaterial(new ImageBrush(img) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) }));
        if (shine > 0) g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromScRgb(1, (float)shine, (float)shine, (float)shine)), power));
        g.Freeze();
        return g;
    }

    public Controller3D()
    {
        Background = Brushes.Transparent; // the whole area takes the mouse
        Cursor = Cursors.SizeAll;
        ToolTip = "Arraste para girar · roda do mouse para zoom · duplo clique para voltar · clique num botão traseiro para editar";
        Child = view;
        view.Camera = camera;

        var lights = new Model3DGroup();
        // three-point light: key from the upper left, soft fill from the right, rim light from behind; low ambient
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x46, 0x46, 0x48)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0xD8, 0xD4, 0xD0), new Vector3D(0.45, -0.55, -0.7)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x58, 0x5C, 0x66), new Vector3D(-0.7, -0.1, -0.5)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x90, 0x88, 0x88), new Vector3D(-0.1, -0.6, 0.8)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x50, 0x50, 0x54), new Vector3D(0.2, 0.8, 0.3)));
        view.Children.Add(new ModelVisual3D { Content = lights });

        var turn = new Transform3DGroup();
        turn.Children.Add(new RotateTransform3D(yaw));
        turn.Children.Add(new RotateTransform3D(pitch));
        root.Transform = turn;
        Build();
        view.Children.Add(new ModelVisual3D { Content = root });

        DataContextChanged += (_, e) => Hook(e.OldValue as MainViewModel, e.NewValue as MainViewModel);
        // nothing is updated while hidden (2D view on); catch up when shown
        IsVisibleChanged += (_, _) => { if (IsVisible) { lastOut = default; lastMacro = PadButtons.None; OnInput(null, EventArgs.Empty); RefreshSlots(); } };
    }

    /// <summary>Turns the model to an angle (degrees), animated. Used by the Frente/Trás toggle and the screenshots.</summary>
    public void Turn(double yawDeg, double pitchDeg) => SnapTo(yawDeg, pitchDeg);

    // ---------------------------------------------------------------- model
    // Proportions of the real pad: about 150 mm wide, 30 mm thick in the middle and 60 mm at the grips, which sweep down and back.

    const double FrontR = 28, BackR = 44; // rounding of the front and back edges of the shell

    static double Smooth(double a, double b, double v) { var t = Math.Clamp((v - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
    /// <summary>0 on the centre of the body, 1 down in the grips.</summary>
    static double Grip(double x, double y) => Smooth(190, 520, y) * Smooth(0.26, 0.74, Math.Abs(x - Cx) / 431);
    /// <summary>Front surface: a gentle dome over the faceplate that falls away toward the grips.</summary>
    static double FrontZ(double x, double y)
    {
        double nx = (x - Cx) / 431;
        return Front + 22 * (1 - nx * nx) * (1 - Smooth(300, 585, y)) + 8 * (1 - Smooth(20, 200, y)) - 62 * Grip(x, y);
    }
    /// <summary>Back surface (negative z): fuller toward the bottom, the grips bulge far back.</summary>
    static double BackZ(double x, double y)
    {
        double nx = (x - Cx) / 431;
        return -Back - 34 * (1 - nx * nx) * Smooth(60, 330, y) - 150 * Grip(x, y);
    }

    void Build()
    {
        Shell();

        // thumbsticks: raised housing with a chrome collar, tall stem, concave cap; tilting from the face
        foreach (var (c, rx, ry, push) in new[] { (G7Layout.LeftStick, lsX, lsY, lsPush), (G7Layout.RightStick, rsX, rsY, rsPush) })
        {
            double z = FrontZ(c.X, c.Y);
            root.Children.Add(Lathe(c, z, new[] { (G7Layout.StickR + 8, -4.0), (G7Layout.StickR + 4, 6.0), (G7Layout.StickR - 4, 9.0), (G7Layout.StickR - 10, 5.0), (0.0, 5.0) }, Housing, 1));
            root.Children.Add(Lathe(c, z + 5, new[] { (27.0, 0.0), (27.0, 3.0), (24.0, 5.0), (19.0, 3.0), (19.0, 0.0) }, Chrome, 1));
            var stick = new Model3DGroup();
            stick.Children.Add(Lathe(c, z + 5, new[] { (17.0, 0.0), (15.0, 30.0), (0.0, 30.0) }, Dark, 1));
            stick.Children.Add(Lathe(c, z + 33, new[] { (14.0, 0.0), (40.0, 2.0), (46.0, 6.0), (47.0, 12.0), (44.0, 16.0), (38.0, 15.0), (24.0, 11.0), (0.0, 9.0) }, StickTop, 1, uvR: 47));
            var t = new Transform3DGroup();
            t.Children.Add(push);
            t.Children.Add(new RotateTransform3D(rx, P(c.X, c.Y, z)));
            t.Children.Add(new RotateTransform3D(ry, P(c.X, c.Y, z)));
            stick.Transform = t;
            root.Children.Add(stick);
        }

        // d-pad: bevelled cross on a raised round base
        var d = G7Layout.DPad;
        double dz = FrontZ(d.X, d.Y);
        root.Children.Add(Lathe(d, dz, new[] { (G7Layout.DPadR + 4, -4.0), (G7Layout.DPadR, 4.0), (G7Layout.DPadR - 6, 5.0), (0.0, 5.0) }, Housing, 1));
        var cross = Densify(Outline(new CombinedGeometry(GeometryCombineMode.Union,
            new RectangleGeometry(new Rect(d.X - 19, d.Y - 52, 38, 104), 8, 8),
            new RectangleGeometry(new Rect(d.X - 52, d.Y - 19, 104, 38), 8, 8))), 8);
        var dpad = Bevelled(cross, dz + 3, dz + 16, 4, DPadMat, DPadMat);
        var dt = new Transform3DGroup();
        dt.Children.Add(new RotateTransform3D(dpX, P(d.X, d.Y, dz)));
        dt.Children.Add(new RotateTransform3D(dpY, P(d.X, d.Y, dz)));
        dpad.Transform = dt;
        root.Children.Add(dpad);

        // face buttons: domed caps with their letters
        FaceButton(PadButtons.Y, G7Layout.Y, "Y", Color.FromRgb(0xF5, 0xC8, 0x3B));
        FaceButton(PadButtons.X, G7Layout.X, "X", Color.FromRgb(0x4A, 0x9B, 0xF2));
        FaceButton(PadButtons.B, G7Layout.B, "B", Color.FromRgb(0xF0, 0x51, 0x4F));
        FaceButton(PadButtons.A, G7Layout.A, "A", Color.FromRgb(0x6C, 0xCB, 0x5F));

        // Xbox button with its white LED ring
        var h = G7Layout.Xbox;
        double hz = FrontZ(h.X, h.Y);
        root.Children.Add(Lathe(h, hz, new[] { (G7Layout.XboxR + 11, -2.0), (G7Layout.XboxR + 10, 3.0), (G7Layout.XboxR + 4, 4.0), (G7Layout.XboxR + 3, -1.0) }, Led, 1));
        Domed(PadButtons.Guide, h, G7Layout.XboxR, 9, 4, Texture(XboxImage(), 0.6, 70));
        Domed(PadButtons.Back, G7Layout.View, G7Layout.SmallR, 7, 3, Dark);
        Domed(PadButtons.Start, G7Layout.Menu, G7Layout.SmallR, 7, 3, Dark);

        // Share and M: small pills
        var share = Bevelled(Densify(Outline(new RectangleGeometry(new Rect(G7Layout.Share.X - 22, G7Layout.Share.Y - 10, 44, 20), 10, 10)), 4),
            FrontZ(G7Layout.Share.X, G7Layout.Share.Y) - 2, FrontZ(G7Layout.Share.X, G7Layout.Share.Y) + 7, 2.5, Dark, Dark);
        var sharePush = new TranslateTransform3D();
        share.Transform = sharePush;
        root.Children.Add(share);
        backs[BackButton.Share] = (share.Children.OfType<GeometryModel3D>().ToArray(), sharePush);
        foreach (var c in share.Children.OfType<GeometryModel3D>()) clickable[c] = BackButton.Share;
        root.Children.Add(Bevelled(Densify(Outline(new RectangleGeometry(new Rect(G7Layout.M.X - 22, G7Layout.M.Y - 10, 44, 20), 10, 10)), 4),
            FrontZ(G7Layout.M.X, G7Layout.M.Y) - 2, FrontZ(G7Layout.M.X, G7Layout.M.Y) + 6, 2.5, Dark, Dark));

        // bumpers along the shoulders, triggers behind them
        Bumpers(PadButtons.LeftShoulder, G7Layout.LeftBumper);
        Bumpers(PadButtons.RightShoulder, G7Layout.RightBumper);
        ltModel = Trigger(214, ltRot);
        rtModel = Trigger(648, rtRot);

        // top edge: USB-C port in the middle, trigger-stop sliders behind each trigger
        root.Children.Add(Box(new Point3D(431 - 24, 30, -26), new Point3D(431 + 24, 44, -10), Port));
        root.Children.Add(Box(new Point3D(300, 78, BackZ(310, 90) - 10), new Point3D(318, 112, BackZ(310, 90) + 4), Housing));
        root.Children.Add(Box(new Point3D(544, 78, BackZ(552, 90) - 10), new Point3D(562, 112, BackZ(552, 90) + 4), Housing));

        // back: label plate and four LED dots in the middle
        double bz = BackZ(431, 250);
        root.Children.Add(Bevelled(Densify(Outline(new RectangleGeometry(new Rect(361, 196, 140, 92), 10, 10)), 6), bz - 3, bz + 6, 2, Plate, Plate, facingBack: true));
        for (int i = 0; i < 4; i++)
            root.Children.Add(Lathe(new Point(404 + i * 18, 324), BackZ(404 + i * 18, 324), new[] { (4.5, 2.0), (4.0, -2.5), (0.0, -3.0) }, LedDim, -1));

        // back buttons: the long paddles low on the grips, the small buttons high (back layout is mirrored: x → 862 - x)
        Paddle(BackButton.R4, G7BackLayout.R4Blade, G7BackLayout.R4);
        Paddle(BackButton.L4, G7BackLayout.L4Blade, G7BackLayout.L4);
        MiniBumper(BackButton.R5, G7BackLayout.R5);
        MiniBumper(BackButton.L5, G7BackLayout.L5);
        BackDetails();
    }

    static readonly Material Housing = Mat(Color.FromRgb(0x18, 0x18, 0x18), 0.25, 30);
    static readonly Material Chrome = Mat(Color.FromRgb(0x9A, 0x9C, 0xA0), 1.0, 90);
    static readonly Material StickTop = Mat(Color.FromRgb(0x22, 0x22, 0x22), 0.12, 15);
    static readonly Material DPadMat = Mat(Color.FromRgb(0x30, 0x30, 0x30), 0.5, 50);
    static readonly Material Port = Mat(Color.FromRgb(0x06, 0x06, 0x06), 0.2, 20);
    static readonly Material Plate = Mat(Color.FromRgb(0x10, 0x10, 0x10), 0.1, 10);
    static readonly Material Led = Glow(Color.FromRgb(0xF4, 0xF4, 0xF4), Color.FromRgb(0xE8, 0xE4, 0xE6));
    static readonly Material LedDim = Glow(Color.FromRgb(0x50, 0x50, 0x50), Color.FromRgb(0x38, 0x38, 0x38));

    /// <summary>The body: front face, rounded edge, side wall, rounded back edge and back face, all one smooth surface.</summary>
    void Shell()
    {
        var body = Densify(Outline(G7Layout.Body), 14);
        var n = InwardNormals(body);
        var frontArt = Texture(ShellImage(new VectorController { ShellOnly = true }), 0.55, 60);
        var backArt = Texture(ShellImage(new VectorControllerBack { ShellOnly = true }), 0.1, 12);

        // rim profile from the edge of the front face round to the edge of the back face: (inset, on front?, offset from that surface)
        var prof = new List<(double d, bool front, double dz)>();
        for (int i = 0; i <= 7; i++) { double a = Math.PI / 2 * i / 7; prof.Add((FrontR * (1 - Math.Sin(a)), true, -FrontR * (1 - Math.Cos(a)))); }
        for (int i = 0; i <= 9; i++) { double a = Math.PI / 2 * i / 9; prof.Add((BackR * (1 - Math.Cos(a)), false, BackR * (1 - Math.Sin(a)))); }

        Point Inset(int i, double d) => new(body[i].X + n[i].X * d, body[i].Y + n[i].Y * d);
        Point3D At(int i, (double d, bool front, double dz) r)
        {
            var q = Inset(i, r.d);
            return P(q.X, q.Y, (r.front ? FrontZ(q.X, q.Y) : BackZ(q.X, q.Y)) + r.dz);
        }

        // rim strips: front half printed with the front art, back half with the back art (the art wraps over the edge)
        var frontRim = new MeshGeometry3D(); var backRim = new MeshGeometry3D();
        int split = 8; // first ring of the back half
        void Strip(MeshGeometry3D m, int from, int to, bool mirror)
        {
            int cols = body.Count;
            for (int k = from; k <= to; k++)
                for (int i = 0; i < cols; i++)
                {
                    m.Positions.Add(At(i, prof[k]));
                    var q = Inset(i, prof[k].d);
                    m.TextureCoordinates.Add(new Point(mirror ? 1 - q.X / G7Layout.Width : q.X / G7Layout.Width, q.Y / G7Layout.Height));
                }
            for (int k = 0; k < to - from; k++)
                for (int i = 0; i < cols; i++)
                {
                    int a = k * cols + i, b = k * cols + (i + 1) % cols, c = a + cols, e = b + cols;
                    m.TriangleIndices.Add(a); m.TriangleIndices.Add(c); m.TriangleIndices.Add(b);
                    m.TriangleIndices.Add(b); m.TriangleIndices.Add(c); m.TriangleIndices.Add(e);
                }
            m.Freeze();
        }
        Strip(frontRim, 0, split - 1, false);
        Strip(backRim, split - 1, prof.Count - 1, true);
        root.Children.Add(new GeometryModel3D(frontRim, frontArt) { BackMaterial = frontArt });
        root.Children.Add(new GeometryModel3D(backRim, backArt) { BackMaterial = backArt });

        // faces: the inset outline, triangulated, subdivided and bent onto the surface
        var frontPoly = Enumerable.Range(0, body.Count).Select(i => Inset(i, prof[0].d)).ToList();
        var backPoly = Enumerable.Range(0, body.Count).Select(i => Inset(i, prof[^1].d)).ToList();
        root.Children.Add(Surface(frontPoly, FrontZ, frontArt, mirror: false, flip: true));
        root.Children.Add(Surface(backPoly, BackZ, backArt, mirror: true, flip: false));
    }

    static GeometryModel3D Surface(List<Point> poly, Func<double, double, double> z, Material m, bool mirror, bool flip)
    {
        var pts = new List<Point>(poly);
        var tris = Triangulate(poly);
        Subdivide(pts, tris, 26);
        var mesh = new MeshGeometry3D();
        foreach (var p in pts)
        {
            mesh.Positions.Add(P(p.X, p.Y, z(p.X, p.Y)));
            mesh.TextureCoordinates.Add(new Point(mirror ? 1 - p.X / G7Layout.Width : p.X / G7Layout.Width, p.Y / G7Layout.Height));
        }
        for (int i = 0; i < tris.Count; i += 3)
        {
            mesh.TriangleIndices.Add(tris[i]);
            mesh.TriangleIndices.Add(flip ? tris[i + 2] : tris[i + 1]);
            mesh.TriangleIndices.Add(flip ? tris[i + 1] : tris[i + 2]);
        }
        mesh.Freeze();
        return new GeometryModel3D(mesh, m) { BackMaterial = m };
    }

    /// <summary>Splits triangles until no edge is longer than <paramref name="max"/>; shared edges share their new points (smooth shading, no cracks).</summary>
    static void Subdivide(List<Point> pts, List<int> tris, double max)
    {
        for (int pass = 0; pass < 8; pass++)
        {
            var mid = new Dictionary<(int, int), int>();
            int Mid(int a, int b)
            {
                var k = a < b ? (a, b) : (b, a);
                if (mid.TryGetValue(k, out var m)) return m;
                pts.Add(new Point((pts[a].X + pts[b].X) / 2, (pts[a].Y + pts[b].Y) / 2));
                return mid[k] = pts.Count - 1;
            }
            bool Long(int a, int b) => (pts[a] - pts[b]).Length > max;
            // an edge is split if it is long, on both triangles that share it, so the result stays conforming
            var split = new HashSet<(int, int)>();
            for (int i = 0; i < tris.Count; i += 3)
                for (int e = 0; e < 3; e++)
                {
                    int a = tris[i + e], b = tris[i + (e + 1) % 3];
                    if (Long(a, b)) split.Add(a < b ? (a, b) : (b, a));
                }
            if (split.Count == 0) return;
            var next = new List<int>();
            for (int i = 0; i < tris.Count; i += 3)
            {
                int a = tris[i], b = tris[i + 1], c = tris[i + 2];
                bool sab = split.Contains(a < b ? (a, b) : (b, a)), sbc = split.Contains(b < c ? (b, c) : (c, b)), sca = split.Contains(c < a ? (c, a) : (a, c));
                int n = (sab ? 1 : 0) + (sbc ? 1 : 0) + (sca ? 1 : 0);
                if (n == 0) { next.AddRange(new[] { a, b, c }); continue; }
                if (n == 3)
                {
                    int ab = Mid(a, b), bc = Mid(b, c), ca = Mid(c, a);
                    next.AddRange(new[] { a, ab, ca, ab, b, bc, ca, bc, c, ab, bc, ca });
                    continue;
                }
                // rotate so the split edges come first
                while (!sab || (n == 2 && !sbc))
                {
                    (a, b, c) = (b, c, a);
                    (sab, sbc, sca) = (sbc, sca, sab);
                }
                if (n == 1) { int ab = Mid(a, b); next.AddRange(new[] { a, ab, c, ab, b, c }); }
                else { int ab = Mid(a, b), bc = Mid(b, c); next.AddRange(new[] { a, ab, c, ab, bc, c, ab, b, bc }); }
            }
            tris.Clear(); tris.AddRange(next);
        }
    }

    /// <summary>Adds points so no edge of the outline is longer than <paramref name="max"/>.</summary>
    static List<Point> Densify(List<Point> poly, double max)
    {
        var r = new List<Point>();
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            int k = Math.Max(1, (int)Math.Ceiling((b - a).Length / max));
            for (int j = 0; j < k; j++) r.Add(a + (b - a) * (j / (double)k));
        }
        return r;
    }

    /// <summary>Unit normals pointing into the polygon, lengthened at corners so insets keep their width.</summary>
    static List<Vector> InwardNormals(List<Point> p)
    {
        int c = p.Count;
        var r = new List<Vector>(c);
        for (int i = 0; i < c; i++)
        {
            var e1 = p[i] - p[(i + c - 1) % c]; var e2 = p[(i + 1) % c] - p[i];
            var n1 = new Vector(-e1.Y, e1.X); n1.Normalize();
            var n2 = new Vector(-e2.Y, e2.X); n2.Normalize();
            var n = n1 + n2;
            if (n.Length < 1e-6) n = n1; else n.Normalize();
            r.Add(n / Math.Max(0.5, Vector.Multiply(n, n1)));
        }
        // flip all if they point out
        var test = p[0] + r[0] * 1.5;
        if (!Inside(p, test)) for (int i = 0; i < c; i++) r[i] = -r[i];
        return r;
    }

    static bool Inside(List<Point> poly, Point t)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if ((poly[i].Y > t.Y) != (poly[j].Y > t.Y) && t.X < (poly[j].X - poly[i].X) * (t.Y - poly[i].Y) / (poly[j].Y - poly[i].Y) + poly[i].X) inside = !inside;
        return inside;
    }

    /// <summary>Surface of revolution around the art point <paramref name="c"/>: profile (radius, height) from the outside in,
    /// heights along <paramref name="dir"/> (+1 toward the front, -1 toward the back). Planar texture over the top.</summary>
    static GeometryModel3D Lathe(Point c, double z0, (double r, double h)[] profile, Material m, int dir, double uvR = 0, int seg = 48)
    {
        var mesh = new MeshGeometry3D();
        double rmax = uvR > 0 ? uvR : profile.Max(x => x.r);
        foreach (var (r, h) in profile)
            for (int i = 0; i < seg; i++)
            {
                double a = 2 * Math.PI * i / seg, x = c.X + r * Math.Cos(a), y = c.Y - r * Math.Sin(a);
                mesh.Positions.Add(P(x, y, z0 + dir * h));
                mesh.TextureCoordinates.Add(new Point((x - c.X) / (2 * rmax) + 0.5, (y - c.Y) / (2 * rmax) + 0.5));
            }
        for (int k = 0; k + 1 < profile.Length; k++)
            for (int i = 0; i < seg; i++)
            {
                int a = k * seg + i, b = k * seg + (i + 1) % seg, d = a + seg, e = b + seg;
                if (dir > 0) { mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(e); mesh.TriangleIndices.Add(d); }
                else { mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(d); mesh.TriangleIndices.Add(e); }
            }
        mesh.Freeze();
        return new GeometryModel3D(mesh, m) { BackMaterial = m };
    }

    /// <summary>Prism with a rounded-off top edge: children[0] = top, [1] = bevel and walls.</summary>
    static Model3DGroup Bevelled(List<Point> poly, double z0, double z1, double bevel, Material top, Material side, bool facingBack = false)
    {
        // facingBack: the "top" looks toward -z (parts on the back of the pad)
        double zt = facingBack ? z0 : z1, zb = facingBack ? z1 : z0, s = facingBack ? -1 : 1;
        var n = InwardNormals(poly);
        var rings = new List<(double d, double z)> { (0, zb), (0, zt - s * bevel) };
        for (int i = 1; i <= 3; i++) { double a = Math.PI / 2 * i / 3; rings.Add((bevel * (1 - Math.Cos(a)), zt - s * bevel * (1 - Math.Sin(a)))); }
        var wall = new MeshGeometry3D();
        int cols = poly.Count;
        foreach (var (d, z) in rings)
            for (int i = 0; i < cols; i++) wall.Positions.Add(P(poly[i].X + n[i].X * d, poly[i].Y + n[i].Y * d, z));
        for (int k = 0; k + 1 < rings.Count; k++)
            for (int i = 0; i < cols; i++)
            {
                int a = k * cols + i, b = k * cols + (i + 1) % cols, c = a + cols, e = b + cols;
                wall.TriangleIndices.Add(a); wall.TriangleIndices.Add(b); wall.TriangleIndices.Add(c);
                wall.TriangleIndices.Add(b); wall.TriangleIndices.Add(e); wall.TriangleIndices.Add(c);
            }
        wall.Freeze();
        var inner = Enumerable.Range(0, cols).Select(i => new Point(poly[i].X + n[i].X * bevel, poly[i].Y + n[i].Y * bevel)).ToList();
        var g = new Model3DGroup();
        g.Children.Add(Cap(inner, zt, top, false));
        g.Children.Add(new GeometryModel3D(wall, side) { BackMaterial = side });
        return g;
    }

    static GeometryModel3D Box(Point3D a, Point3D b, Material m)
    {
        // a, b: opposite corners in art coordinates (x, y down, z)
        var mesh = new MeshGeometry3D();
        double[] xs = { a.X, b.X }, ys = { a.Y, b.Y }, zs = { a.Z, b.Z };
        for (int i = 0; i < 8; i++) mesh.Positions.Add(P(xs[i & 1], ys[(i >> 1) & 1], zs[(i >> 2) & 1]));
        int[] f = { 0, 1, 3, 0, 3, 2, 4, 6, 7, 4, 7, 5, 0, 4, 5, 0, 5, 1, 2, 3, 7, 2, 7, 6, 0, 2, 6, 0, 6, 4, 1, 5, 7, 1, 7, 3 };
        foreach (var i in f) mesh.TriangleIndices.Add(i);
        mesh.Freeze();
        return new GeometryModel3D(mesh, m) { BackMaterial = m };
    }

    void FaceButton(PadButtons b, Point c, string letter, Color col) => Domed(b, c, G7Layout.FaceR, 12, 6, Texture(LetterImage(letter, col), 0.7, 80));

    /// <summary>Round button standing <paramref name="h"/> above the face with a dome of <paramref name="dome"/> on top.</summary>
    void Domed(PadButtons b, Point c, double r, double h, double dome, Material top)
    {
        double z = FrontZ(c.X, c.Y);
        var prof = new List<(double, double)> { (r, -4) , (r, h) };
        for (int i = 1; i <= 6; i++) { double a = Math.PI / 2 * i / 6; prof.Add((r * Math.Cos(a), h + dome * Math.Sin(a))); }
        var cap = Lathe(c, z, prof.ToArray(), top, 1, uvR: r);
        var g = new Model3DGroup();
        g.Children.Add(cap);
        var push = new TranslateTransform3D();
        g.Transform = push;
        root.Children.Add(g);
        buttons[b] = (cap, push, top);
    }

    void Bumpers(PadButtons b, Geometry shape)
    {
        var m = Bevelled(Densify(Outline(shape), 10), -38, 10, 6, Bumper, Bumper);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        buttons[b] = ((GeometryModel3D)m.Children[0], push, Bumper);
    }

    GeometryModel3D Trigger(double x, AxisAngleRotation3D rot)
    {
        // side profile (art y, z): a curved finger rest above and behind the top edge, hinged near the shell
        var profile = new[] { new Point(60, -50), new Point(22, -52), new Point(-4, -62), new Point(-20, -84), new Point(-22, -110), new Point(-8, -130),
                              new Point(18, -138), new Point(44, -130), new Point(54, -112), new Point(40, -96), new Point(34, -78), new Point(48, -62) };
        var mesh = new MeshGeometry3D();
        var pivot = new Point(40, -58);
        profile = profile.Select(p => pivot + (p - pivot) * 0.74).ToArray();
        ExtrudeAlongX(mesh, profile, x - 46, x + 46);
        var model = new GeometryModel3D(mesh, Rubber) { BackMaterial = Rubber };
        model.Transform = new RotateTransform3D(rot, P(x, 50, -56));
        root.Children.Add(model);
        return model;
    }

    void Paddle(BackButton b, Geometry backBlade, Point backCentre)
    {
        // a rounded tab on the inner side of the grip, a little smaller than the 2D outline
        var c = new Point(G7Layout.Width - backCentre.X, backCentre.Y);
        var flat = Outline(backBlade).Select(p => new Point(G7Layout.Width - p.X, p.Y)).Reverse().ToList();
        var poly = flat.Select(p => c + (p - c) * 1.05).ToList();
        double z = BackZ(c.X, c.Y);
        // the recessed well the paddle sits in
        root.Children.Add(Bevelled(Densify(flat.Select(p => c + (p - c) * 1.3).ToList(), 6), z - 4, z + 1.5, 2, Port, Port, facingBack: true));
        var m = Bevelled(Densify(poly, 6), z - 12, z + 10, 4, Blade, Blade, facingBack: true);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        backs[b] = (m.Children.OfType<GeometryModel3D>().ToArray(), push);
        foreach (var x in m.Children.OfType<GeometryModel3D>()) clickable[x] = b;
    }

    // y of the shell's top (or bottom) edge at x, from the outline
    static double EdgeY(double x, bool top)
    {
        var pts = Outline(G7Layout.Body).Where(p => Math.Abs(p.X - x) < 14).Select(p => p.Y).ToList();
        return top ? pts.Min() : pts.Max();
    }

    void MiniBumper(BackButton b, Point backPos)
    {
        // L5/R5: short rectangular "mini bumpers" on the top face, inside the bumpers, beside the USB-C port; pressed downwards
        double x = G7Layout.Width - backPos.X, top = EdgeY(x, true);
        var poly = Outline(new RectangleGeometry(new Rect(x - G7BackLayout.MiniW / 2, top - 9, G7BackLayout.MiniW, 22), 7, 7)).ToList();
        var m = Bevelled(Densify(poly, 5), -44, -10, 3, Blade, Blade, facingBack: true);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        backs[b] = (m.Children.OfType<GeometryModel3D>().ToArray(), push);
        foreach (var c in m.Children.OfType<GeometryModel3D>()) clickable[c] = b;
    }

    void BackDetails()
    {
        // recessed slot beside the USB-C port
        double t = EdgeY(380, true);
        root.Children.Add(Box(new Point3D(372, t - 2, -24), new Point3D(388, t + 6, -12), Port));

        // back, centre: mode switch (BT / wired / 2.4G) and reset hole under the label plate
        double sz = BackZ(431, 300);
        root.Children.Add(Bevelled(Densify(Outline(new RectangleGeometry(new Rect(406, 292, 50, 14), 7, 7)), 4), sz - 2, sz + 2, 1.5, Port, Port, facingBack: true));
        root.Children.Add(Box(new Point3D(412, 294, sz - 6), new Point3D(424, 304, sz + 2), Grey));
        root.Children.Add(Lathe(new Point(476, 299), BackZ(476, 299), new[] { (4.0, 1.5), (3.0, -1.0), (0.0, -1.2) }, Port, -1));

        // paddle latches beside each paddle (back layout mirrored)
        foreach (var (pc, dx) in new[] { (G7BackLayout.R4, 1.0), (G7BackLayout.L4, -1.0) })
        {
            double lx = G7Layout.Width - pc.X - dx * 62, ly = pc.Y - 82, lz = BackZ(lx, ly);
            root.Children.Add(Bevelled(Densify(Outline(new RectangleGeometry(new Rect(lx - 12, ly - 6, 24, 12), 5, 5)), 4), lz - 2, lz + 3, 1.5, Housing, Housing, facingBack: true));
        }

        // bottom edge: 3.5 mm jack, mute and pairing buttons, three LED dots
        double by = EdgeY(431, false);
        var jack = Lathe(new Point(431, Cy), 0, new[] { (8.0, 0.0), (8.0, 4.0), (4.0, 4.0), (4.0, -6.0) }, Chrome, 1, 0, 32);
        jack.Transform = new Transform3DGroup { Children = { new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(1, 0, 0), 90)), new TranslateTransform3D(0, Cy - by + 2, -6) } };
        root.Children.Add(jack);
        foreach (var bx in new[] { 392.0, 470.0 })
            root.Children.Add(Box(new Point3D(bx - 8, EdgeY(bx, false) - 4, -14), new Point3D(bx + 8, EdgeY(bx, false) + 3, -4), Housing));
        for (int i = 0; i < 3; i++)
        {
            double lx = 418 + i * 13;
            root.Children.Add(Box(new Point3D(lx - 2.5, EdgeY(lx, false) - 2, -24), new Point3D(lx + 2.5, EdgeY(lx, false) + 1, -19), i == 0 ? Led : LedDim));
        }
    }

    // ---------------------------------------------------------------- textures

    static ImageSource ShellImage(FrameworkElement e)
    {
        const double k = 2; // texture at twice the art size: sharp when zoomed in
        var w = G7Layout.Width * k; var h = G7Layout.Height * k;
        e.Measure(new Size(w, h)); e.Arrange(new Rect(0, 0, w, h));
        var bmp = new RenderTargetBitmap((int)w, (int)h, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(e);
        bmp.Freeze();
        return bmp;
    }

    static ImageSource LetterImage(string letter, Color col)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new RadialGradientBrush(Color.FromRgb(0x3A, 0x3A, 0x3A), Color.FromRgb(0x0C, 0x0C, 0x0C)) { GradientOrigin = new Point(0.36, 0.28) }, null, new Rect(0, 0, 128, 128));
            var ft = new FormattedText(letter, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), 76, new SolidColorBrush(col), 1);
            dc.DrawText(ft, new Point(64 - ft.Width / 2, 64 - ft.Height / 2));
        }
        return Bake(dv, 128);
    }

    static ImageSource XboxImage()
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new RadialGradientBrush(Color.FromRgb(0x3C, 0x3C, 0x3C), Color.FromRgb(0x06, 0x06, 0x06)) { GradientOrigin = new Point(0.36, 0.3) }, null, new Rect(0, 0, 128, 128));
            // the 2D mark is drawn around the Xbox button's art position: move it to the texture centre
            double s = 128 / (2 * G7Layout.XboxR);
            dc.PushTransform(new MatrixTransform(s, 0, 0, s, 64 - G7Layout.Xbox.X * s, 64 - G7Layout.Xbox.Y * s));
            dc.DrawGeometry(new SolidColorBrush(Color.FromRgb(0xEE, 0xEE, 0xEE)), null, VectorController.XboxMark);
            dc.Pop();
        }
        return Bake(dv, 128);
    }

    static ImageSource Bake(Visual v, int size)
    {
        var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(v);
        bmp.Freeze();
        return bmp;
    }

    // ---------------------------------------------------------------- meshes

    /// <summary>First figure of a geometry as a counter-clockwise (in art space) polygon.</summary>
    static List<Point> Outline(Geometry g)
    {
        var flat = g.GetFlattenedPathGeometry(0.4, ToleranceType.Absolute);
        var pts = new List<Point>();
        var fig = flat.Figures.OrderByDescending(f => f.GetFlattenedPathFigure().Segments.Count).First();
        pts.Add(fig.StartPoint);
        foreach (var s in fig.Segments)
        {
            if (s is PolyLineSegment pl) pts.AddRange(pl.Points);
            else if (s is LineSegment l) pts.Add(l.Point);
        }
        var clean = new List<Point>();
        foreach (var p in pts) if (clean.Count == 0 || (p - clean[^1]).Length > 0.25) clean.Add(p);
        if (clean.Count > 2 && (clean[0] - clean[^1]).Length < 0.25) clean.RemoveAt(clean.Count - 1);
        if (Area(clean) < 0) clean.Reverse();
        return clean;
    }

    static double Area(IList<Point> p)
    {
        double a = 0;
        for (int i = 0; i < p.Count; i++) { var q = p[i]; var r = p[(i + 1) % p.Count]; a += q.X * r.Y - r.X * q.Y; }
        return a / 2;
    }

    /// <summary>Ear clipping: triangles of a simple polygon (indices into <paramref name="p"/>), same winding as the polygon.</summary>
    public static List<int> Triangulate(IList<Point> p)
    {
        var idx = Enumerable.Range(0, p.Count).ToList();
        var tris = new List<int>();
        bool ccw = Area(p) > 0;
        int guard = 0;
        while (idx.Count > 3 && guard++ < 20000)
        {
            bool clipped = false;
            for (int i = 0; i < idx.Count; i++)
            {
                int a = idx[(i + idx.Count - 1) % idx.Count], b = idx[i], c = idx[(i + 1) % idx.Count];
                double cross = (p[b].X - p[a].X) * (p[c].Y - p[a].Y) - (p[b].Y - p[a].Y) * (p[c].X - p[a].X);
                if (ccw ? cross <= 1e-9 : cross >= -1e-9) continue; // reflex
                bool inside = false;
                foreach (var j in idx)
                {
                    if (j == a || j == b || j == c) continue;
                    if (InTriangle(p[j], p[a], p[b], p[c])) { inside = true; break; }
                }
                if (inside) continue;
                tris.Add(a); tris.Add(b); tris.Add(c);
                idx.RemoveAt(i);
                clipped = true;
                break;
            }
            if (!clipped) break; // degenerate rest: fan it
        }
        for (int i = 1; i + 1 < idx.Count; i++) { tris.Add(idx[0]); tris.Add(idx[i]); tris.Add(idx[i + 1]); }
        return tris;
    }

    static bool InTriangle(Point p, Point a, Point b, Point c)
    {
        double d1 = (p.X - b.X) * (a.Y - b.Y) - (a.X - b.X) * (p.Y - b.Y);
        double d2 = (p.X - c.X) * (b.Y - c.Y) - (b.X - c.X) * (p.Y - c.Y);
        double d3 = (p.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (p.Y - a.Y);
        bool neg = d1 < 0 || d2 < 0 || d3 < 0, pos = d1 > 0 || d2 > 0 || d3 > 0;
        return !(neg && pos);
    }

    /// <summary>Flat face of the polygon at depth z, textured with the art (u = x/862, v = y/585; mirrored for the back).</summary>
    static GeometryModel3D Cap(List<Point> poly, double z, Material m, bool mirrorU)
    {
        var mesh = new MeshGeometry3D();
        foreach (var p in poly)
        {
            mesh.Positions.Add(P(p.X, p.Y, z));
            mesh.TextureCoordinates.Add(new Point(mirrorU ? 1 - p.X / G7Layout.Width : p.X / G7Layout.Width, p.Y / G7Layout.Height));
        }
        // art y points down, 3D y up: a CCW art polygon is CW seen from +z, so flip for the front face
        var t = Triangulate(poly);
        for (int i = 0; i < t.Count; i += 3)
        {
            if (z > 0) { mesh.TriangleIndices.Add(t[i]); mesh.TriangleIndices.Add(t[i + 2]); mesh.TriangleIndices.Add(t[i + 1]); }
            else { mesh.TriangleIndices.Add(t[i]); mesh.TriangleIndices.Add(t[i + 1]); mesh.TriangleIndices.Add(t[i + 2]); }
        }
        mesh.Freeze();
        return new GeometryModel3D(mesh, m) { BackMaterial = m };
    }

    static GeometryModel3D Walls(List<Point> poly, double z0, double z1, Material m)
    {
        var mesh = new MeshGeometry3D();
        for (int i = 0; i < poly.Count; i++)
        {
            var a = poly[i]; var b = poly[(i + 1) % poly.Count];
            int k = mesh.Positions.Count;
            mesh.Positions.Add(P(a.X, a.Y, z0)); mesh.Positions.Add(P(b.X, b.Y, z0));
            mesh.Positions.Add(P(b.X, b.Y, z1)); mesh.Positions.Add(P(a.X, a.Y, z1));
            mesh.TriangleIndices.Add(k); mesh.TriangleIndices.Add(k + 1); mesh.TriangleIndices.Add(k + 2);
            mesh.TriangleIndices.Add(k); mesh.TriangleIndices.Add(k + 2); mesh.TriangleIndices.Add(k + 3);
        }
        mesh.Freeze();
        return new GeometryModel3D(mesh, m) { BackMaterial = m };
    }

    /// <summary>Solid prism: children[0] = top (z1), [1] = bottom (z0), [2] = walls.</summary>
    static Model3DGroup Prism(List<Point> poly, double z0, double z1, Material top, Material side)
    {
        var g = new Model3DGroup();
        g.Children.Add(Cap(poly, z1, top, false));
        g.Children.Add(Cap(poly, z0, side, false));
        g.Children.Add(Walls(poly, z0, z1, side));
        return g;
    }

    /// <summary>Cylinder along z: children[0] = top cap (z1, textured), [1] = bottom cap (z0), [2] = side.</summary>
    static Model3DGroup Cylinder(Point c, double r, double z0, double z1, Material top, Material side, int n = 40)
    {
        var poly = new List<Point>();
        for (int i = 0; i < n; i++) { double a = 2 * Math.PI * i / n; poly.Add(new Point(c.X + r * Math.Cos(a), c.Y - r * Math.Sin(a))); }
        if (Area(poly) < 0) poly.Reverse();
        var g = new Model3DGroup();
        var capTop = new MeshGeometry3D();
        foreach (var p in poly)
        {
            capTop.Positions.Add(P(p.X, p.Y, z1));
            capTop.TextureCoordinates.Add(new Point((p.X - c.X) / (2 * r) + 0.5, (p.Y - c.Y) / (2 * r) + 0.5));
        }
        for (int i = 1; i + 1 < poly.Count; i++) { capTop.TriangleIndices.Add(0); capTop.TriangleIndices.Add(i + 1); capTop.TriangleIndices.Add(i); }
        capTop.Freeze();
        g.Children.Add(new GeometryModel3D(capTop, top) { BackMaterial = top });
        var capBottom = new MeshGeometry3D();
        foreach (var p in poly) capBottom.Positions.Add(P(p.X, p.Y, z0));
        for (int i = 1; i + 1 < poly.Count; i++) { capBottom.TriangleIndices.Add(0); capBottom.TriangleIndices.Add(i); capBottom.TriangleIndices.Add(i + 1); }
        capBottom.Freeze();
        g.Children.Add(new GeometryModel3D(capBottom, side) { BackMaterial = side });
        g.Children.Add(Walls(poly, z0, z1, side));
        return g;
    }

    /// <summary>Extrudes a side profile (art y, z) across x from <paramref name="x0"/> to <paramref name="x1"/>.</summary>
    static void ExtrudeAlongX(MeshGeometry3D mesh, IList<Point> profile, double x0, double x1)
    {
        var tri = Triangulate(profile);
        int n = profile.Count;
        foreach (var x in new[] { x0, x1 })
            foreach (var p in profile) mesh.Positions.Add(P(x, p.X, p.Y));
        for (int i = 0; i < tri.Count; i += 3)
        {
            mesh.TriangleIndices.Add(tri[i]); mesh.TriangleIndices.Add(tri[i + 2]); mesh.TriangleIndices.Add(tri[i + 1]);
            mesh.TriangleIndices.Add(n + tri[i]); mesh.TriangleIndices.Add(n + tri[i + 1]); mesh.TriangleIndices.Add(n + tri[i + 2]);
        }
        for (int i = 0; i < n; i++)
        {
            int a = i, b = (i + 1) % n;
            mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(b); mesh.TriangleIndices.Add(n + b);
            mesh.TriangleIndices.Add(a); mesh.TriangleIndices.Add(n + b); mesh.TriangleIndices.Add(n + a);
        }
        mesh.Freeze();
    }

    // ---------------------------------------------------------------- live input

    void OnMonitor(DependencyPropertyChangedEventArgs e)
    {
        if (e.OldValue is InputMonitorViewModel o) o.Changed -= OnInput;
        if (e.NewValue is InputMonitorViewModel n) n.Changed += OnInput;
        OnInput(null, EventArgs.Empty);
    }

    PadState lastOut = new(PadButtons.None, 1, 1, 1, 1, 1, 1);
    PadButtons lastMacro;
    void OnInput(object? sender, EventArgs e)
    {
        if (Monitor is not { } m || !IsVisible) return;
        var o = m.Output;
        if (o == lastOut && m.MacroButtons == lastMacro) return;
        lastOut = o; lastMacro = m.MacroButtons;
        foreach (var (b, part) in buttons)
        {
            bool down = (o.Buttons & b) != 0;
            bool macro = down && (m.MacroButtons & b) != 0 && (m.Physical.Buttons & b) == 0;
            var mat = down ? Lit(b, part.Idle, macro) : part.Idle;
            if (!ReferenceEquals(part.Model.Material, mat)) { part.Model.Material = mat; part.Model.BackMaterial = mat; }
            double depth = b is PadButtons.LeftShoulder or PadButtons.RightShoulder ? 0 : -5;
            part.Push.OffsetZ = down ? depth : 0;
            if (b is PadButtons.LeftShoulder or PadButtons.RightShoulder) part.Push.OffsetY = down ? -4 : 0;
        }
        const double tilt = 22;
        lsX.Angle = o.LeftX / 32767.0 * tilt; lsY.Angle = -o.LeftY / 32767.0 * tilt;
        rsX.Angle = o.RightX / 32767.0 * tilt; rsY.Angle = -o.RightY / 32767.0 * tilt;
        lsPush.OffsetZ = (o.Buttons & PadButtons.LeftThumb) != 0 ? -6 : 0;
        rsPush.OffsetZ = (o.Buttons & PadButtons.RightThumb) != 0 ? -6 : 0;
        dpX.Angle = (o.Buttons & PadButtons.DPadRight) != 0 ? 6 : (o.Buttons & PadButtons.DPadLeft) != 0 ? -6 : 0;
        dpY.Angle = (o.Buttons & PadButtons.DPadDown) != 0 ? 6 : (o.Buttons & PadButtons.DPadUp) != 0 ? -6 : 0;
        ltRot.Angle = -o.LeftTrigger / 255.0 * 24;
        rtRot.Angle = -o.RightTrigger / 255.0 * 24;
        SetTrigger(ltModel, o.LeftTrigger, m.MacroAxes[(int)PadAxis.LeftTrigger]);
        SetTrigger(rtModel, o.RightTrigger, m.MacroAxes[(int)PadAxis.RightTrigger]);
    }

    /// <summary>Pressed look that keeps the button's own face (letter, Xbox mark): its texture plus a white or red glow.</summary>
    readonly Dictionary<(PadButtons, bool), Material> lit = new();
    Material Lit(PadButtons b, Material idle, bool macro)
    {
        if (idle is not MaterialGroup { Children.Count: > 0 } g || g.Children[0] is not DiffuseMaterial { Brush: ImageBrush }) return macro ? PressedRed : PressedWhite;
        if (lit.TryGetValue((b, macro), out var m)) return m;
        var mg = new MaterialGroup();
        mg.Children.Add(g.Children[0]);
        mg.Children.Add(new EmissiveMaterial(new SolidColorBrush(macro ? Color.FromRgb(0xC0, 0x20, 0x28) : Color.FromRgb(0x90, 0x90, 0x90))));
        mg.Freeze();
        return lit[(b, macro)] = mg;
    }

    static void SetTrigger(GeometryModel3D? t, byte v, bool macro)
    {
        if (t is null) return;
        var mat = v < 20 ? Rubber : macro ? PressedRed : PressedWhite;
        if (!ReferenceEquals(t.Material, mat)) { t.Material = mat; t.BackMaterial = mat; }
    }

    // back buttons follow the macro slots: pressed, selected, has a macro
    MainViewModel? vm;
    void Hook(MainViewModel? old, MainViewModel? now)
    {
        if (old is not null) { old.Bindings.CollectionChanged -= OnSlots; foreach (var b in old.Bindings) b.PropertyChanged -= OnSlot; }
        vm = now;
        if (now is not null) { now.Bindings.CollectionChanged += OnSlots; foreach (var b in now.Bindings) b.PropertyChanged += OnSlot; }
        RefreshSlots();
    }
    void OnSlots(object? s, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null) foreach (BindingViewModel b in e.OldItems) b.PropertyChanged -= OnSlot;
        if (e.NewItems is not null) foreach (BindingViewModel b in e.NewItems) b.PropertyChanged += OnSlot;
        if (e.Action == NotifyCollectionChangedAction.Reset && vm is not null) foreach (var b in vm.Bindings) { b.PropertyChanged -= OnSlot; b.PropertyChanged += OnSlot; }
        RefreshSlots();
    }
    void OnSlot(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(BindingViewModel.IsPressed) or nameof(BindingViewModel.IsSelected) or "Enabled") RefreshSlots();
    }

    void RefreshSlots()
    {
        foreach (var (b, part) in backs)
        {
            var slot = vm?.Bindings.FirstOrDefault(x => x.Button == b);
            var idle = b == BackButton.Share ? Dark : Blade;
            var mat = slot is null ? idle
                : slot.IsPressed ? PressedRed : slot.IsSelected ? Selected : slot.Enabled ? Enabled : idle;
            foreach (var model in part.Models)
                if (!ReferenceEquals(model.Material, mat)) { model.Material = mat; model.BackMaterial = mat; }
            bool down = slot?.IsPressed == true;
            if (b == BackButton.Share) part.Push.OffsetZ = down ? -4 : 0;
            else if (b is BackButton.L5 or BackButton.R5) part.Push.OffsetY = down ? -4 : 0;
            else part.Push.OffsetZ = down ? 5 : 0;
        }
    }

    // ---------------------------------------------------------------- turning, zoom, clicks

    Point? dragFrom;
    bool dragged;
    double yawAtDrag, pitchAtDrag;

    void SnapTo(double targetYaw, double targetPitch)
    {
        double from = yaw.Angle;
        yaw.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
        pitch.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
        yaw.Angle = from;
        // the shortest way round
        double to = targetYaw;
        while (to - from > 180) to -= 360;
        while (from - to > 180) to += 360;
        var ease = new CubicEase { EasingMode = EasingMode.EaseInOut };
        var t = TimeSpan.FromMilliseconds(520);
        var a = new DoubleAnimation(from, to, t) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        a.Completed += (_, _) => yaw.Angle = to;
        var b = new DoubleAnimation(pitch.Angle, targetPitch, t) { EasingFunction = ease, FillBehavior = FillBehavior.Stop };
        b.Completed += (_, _) => pitch.Angle = targetPitch;
        yaw.BeginAnimation(AxisAngleRotation3D.AngleProperty, a);
        pitch.BeginAnimation(AxisAngleRotation3D.AngleProperty, b);
    }

    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonDown(e);
        if (e.ClickCount == 2) { camera.Position = new Point3D(0, 0, Home); SnapTo(ShowBack ? BackYaw : FrontYaw, Tilt); e.Handled = true; return; }
        // stop a running snap where it is
        double y = yaw.Angle, p = pitch.Angle;
        yaw.BeginAnimation(AxisAngleRotation3D.AngleProperty, null); pitch.BeginAnimation(AxisAngleRotation3D.AngleProperty, null);
        yaw.Angle = y; pitch.Angle = p;
        dragFrom = e.GetPosition(this); dragged = false;
        yawAtDrag = y; pitchAtDrag = p;
        CaptureMouse();
        e.Handled = true;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (dragFrom is not Point f || e.LeftButton != MouseButtonState.Pressed) return;
        var d = e.GetPosition(this) - f;
        if (!dragged && d.Length < 4) return;
        dragged = true;
        yaw.Angle = yawAtDrag + d.X * 0.45;
        pitch.Angle = Math.Clamp(pitchAtDrag + d.Y * 0.35, -65, 65);
    }

    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
    {
        base.OnMouseLeftButtonUp(e);
        ReleaseMouseCapture();
        var at = e.GetPosition(view);
        bool click = dragFrom is not null && !dragged;
        dragFrom = null;
        if (!click || vm is null) return;
        BackButton? hit = null;
        VisualTreeHelper.HitTest(view, null, r =>
        {
            if (r is RayMeshGeometry3DHitTestResult m && m.ModelHit is GeometryModel3D g && clickable.TryGetValue(g, out var b)) { hit = b; return HitTestResultBehavior.Stop; }
            return HitTestResultBehavior.Continue;
        }, new PointHitTestParameters(at));
        if (hit is BackButton bb && vm.Bindings.FirstOrDefault(x => x.Button == bb) is { } slot) vm.SelectCommand.Execute(slot);
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        camera.Position = new Point3D(0, 0, Math.Clamp(camera.Position.Z - e.Delta * 0.8, 900, 3000));
        e.Handled = true;
    }
}
