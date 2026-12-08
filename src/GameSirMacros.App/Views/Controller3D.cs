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
        nameof(ShowBack), typeof(bool), typeof(Controller3D), new PropertyMetadata(false, (d, e) => ((Controller3D)d).SnapTo((bool)e.NewValue ? 180 : 0, 0)));
    public bool ShowBack { get => (bool)GetValue(ShowBackProperty); set => SetValue(ShowBackProperty, value); }

    /// <summary>True when the PC draws 3D on the graphics card (tier 2). Without it the 2D view is used.</summary>
    public static bool HardwareOk => RenderCapability.Tier >> 16 >= 2;

    // art space (862×585, y down) → 3D (centred, y up); front face at +Front, back face at -Back
    const double Cx = 431, Cy = 292, Front = 22, Back = 34, Home = 1850;
    static Point3D P(double x, double y, double z) => new(x - Cx, Cy - y, z);

    readonly Viewport3D view = new() { ClipToBounds = true };
    readonly PerspectiveCamera camera = new() { Position = new Point3D(0, 0, Home), LookDirection = new Vector3D(0, 0, -1), UpDirection = new Vector3D(0, 1, 0), FieldOfView = 38 };
    readonly AxisAngleRotation3D yaw = new(new Vector3D(0, 1, 0), 0), pitch = new(new Vector3D(1, 0, 0), 0);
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

    static Material Mat(Color c, double shine)
    {
        var g = new MaterialGroup();
        g.Children.Add(new DiffuseMaterial(new SolidColorBrush(c)));
        if (shine > 0) g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromScRgb(1, (float)shine, (float)shine, (float)shine)), 40));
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
    static Material Texture(ImageSource img, double shine = 0.3)
    {
        var g = new MaterialGroup();
        g.Children.Add(new DiffuseMaterial(new ImageBrush(img) { ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, 0, 1, 1) }));
        if (shine > 0) g.Children.Add(new SpecularMaterial(new SolidColorBrush(Color.FromScRgb(1, (float)shine, (float)shine, (float)shine)), 50));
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
        lights.Children.Add(new AmbientLight(Color.FromRgb(0x5A, 0x5A, 0x5A)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0xC8, 0xC8, 0xC8), new Vector3D(-0.4, -0.5, -1)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x80, 0x80, 0x88), new Vector3D(0.6, 0.3, 1)));
        lights.Children.Add(new DirectionalLight(Color.FromRgb(0x78, 0x78, 0x78), new Vector3D(-0.3, -0.4, 0.9)));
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

    void Build()
    {
        // shell: the app's own 2D drawing (without the controls) printed on the front and back faces
        var body = Outline(G7Layout.Body);
        var frontArt = Texture(ShellImage(new VectorController { ShellOnly = true }));
        var backArt = Texture(ShellImage(new VectorControllerBack { ShellOnly = true }));
        root.Children.Add(Cap(body, Front, frontArt, mirrorU: false));
        root.Children.Add(Cap(body, -Back, backArt, mirrorU: true));
        root.Children.Add(Walls(body, -Back, Front, Side));

        // thumbsticks: shaft + cap, tilting from the face
        root.Children.Add(Stick(G7Layout.LeftStick, lsX, lsY, lsPush));
        root.Children.Add(Stick(G7Layout.RightStick, rsX, rsY, rsPush));

        // d-pad
        var cross = Outline(new CombinedGeometry(GeometryCombineMode.Union,
            new RectangleGeometry(new Rect(G7Layout.DPad.X - 19, G7Layout.DPad.Y - 50, 38, 100), 7, 7),
            new RectangleGeometry(new Rect(G7Layout.DPad.X - 50, G7Layout.DPad.Y - 19, 100, 38), 7, 7)));
        var dpad = Prism(cross, Front, Front + 9, Grey, Grey);
        var dt = new Transform3DGroup();
        dt.Children.Add(new RotateTransform3D(dpX, P(G7Layout.DPad.X, G7Layout.DPad.Y, Front)));
        dt.Children.Add(new RotateTransform3D(dpY, P(G7Layout.DPad.X, G7Layout.DPad.Y, Front)));
        dpad.Transform = dt;
        root.Children.Add(dpad);

        // face buttons, Xbox, View/Menu, Share/M
        FaceButton(PadButtons.Y, G7Layout.Y, "Y", Color.FromRgb(0xF5, 0xC8, 0x3B));
        FaceButton(PadButtons.X, G7Layout.X, "X", Color.FromRgb(0x4A, 0x9B, 0xF2));
        FaceButton(PadButtons.B, G7Layout.B, "B", Color.FromRgb(0xF0, 0x51, 0x4F));
        FaceButton(PadButtons.A, G7Layout.A, "A", Color.FromRgb(0x6C, 0xCB, 0x5F));
        Round(PadButtons.Guide, G7Layout.Xbox, G7Layout.XboxR, 8, Texture(XboxImage(), 0.5));
        Round(PadButtons.Back, G7Layout.View, G7Layout.SmallR, 6, Dark);
        Round(PadButtons.Start, G7Layout.Menu, G7Layout.SmallR, 6, Dark);
        var share = Prism(Outline(new RectangleGeometry(new Rect(G7Layout.Share.X - 22, G7Layout.Share.Y - 10, 44, 20), 10, 10)), Front, Front + 6, Dark, Dark);
        var sharePush = new TranslateTransform3D();
        share.Transform = sharePush;
        root.Children.Add(share);
        backs[BackButton.Share] = (new[] { (GeometryModel3D)share.Children[0] }, sharePush);
        foreach (var c in share.Children.OfType<GeometryModel3D>()) clickable[c] = BackButton.Share;
        root.Children.Add(Prism(Outline(new RectangleGeometry(new Rect(G7Layout.M.X - 22, G7Layout.M.Y - 10, 44, 20), 10, 10)), Front, Front + 6, Dark, Dark));

        // bumpers on the top edge
        Bumpers(PadButtons.LeftShoulder, G7Layout.LeftBumper);
        Bumpers(PadButtons.RightShoulder, G7Layout.RightBumper);

        // triggers behind the bumpers, hinged at the top of the shell
        ltModel = Trigger(214, ltRot);
        rtModel = Trigger(648, rtRot);

        // back buttons (on the back face; the back layout is mirrored, so x → 862 - x)
        Paddle(BackButton.R4, G7BackLayout.R4Blade);
        Paddle(BackButton.L4, G7BackLayout.L4Blade);
        UpperBack(BackButton.R5, G7BackLayout.R5);
        UpperBack(BackButton.L5, G7BackLayout.L5);
    }

    void FaceButton(PadButtons b, Point c, string letter, Color col) => Round(b, c, G7Layout.FaceR, 10, Texture(LetterImage(letter, col), 0.6));

    void Round(PadButtons b, Point c, double r, double h, Material top)
    {
        var m = Cylinder(c, r, Front, Front + h, top, Dark);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        buttons[b] = ((GeometryModel3D)m.Children[0], push, top);
    }

    void Bumpers(PadButtons b, Geometry g)
    {
        var m = Prism(Outline(g), -12, 12, Bumper, Bumper);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        buttons[b] = ((GeometryModel3D)m.Children[0], push, Bumper);
    }

    GeometryModel3D Trigger(double x, AxisAngleRotation3D rot)
    {
        // side profile (art y, z): a curved finger rest sticking out above and behind the top edge
        var profile = new[] { new Point(40, -12), new Point(10, -14), new Point(-12, -24), new Point(-18, -40), new Point(-6, -54), new Point(24, -58), new Point(44, -44) };
        var mesh = new MeshGeometry3D();
        ExtrudeAlongX(mesh, profile, x - 52, x + 52);
        var model = new GeometryModel3D(mesh, Rubber) { BackMaterial = Rubber };
        model.Transform = new RotateTransform3D(rot, P(x, 30, -12));
        root.Children.Add(model);
        return model;
    }

    void Paddle(BackButton b, Geometry backBlade)
    {
        var poly = Outline(backBlade).Select(p => new Point(G7Layout.Width - p.X, p.Y)).Reverse().ToList();
        var m = Prism(poly, -Back - 9, -Back, Blade, Blade);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        backs[b] = (m.Children.OfType<GeometryModel3D>().ToArray(), push);
        foreach (var c in m.Children.OfType<GeometryModel3D>()) clickable[c] = b;
    }

    void UpperBack(BackButton b, Point backPos)
    {
        var c = new Point(G7Layout.Width - backPos.X, backPos.Y);
        var m = Cylinder(c, G7BackLayout.UpperR, -Back - 8, -Back, Blade, Blade);
        var push = new TranslateTransform3D();
        m.Transform = push;
        root.Children.Add(m);
        backs[b] = (m.Children.OfType<GeometryModel3D>().ToArray(), push);
        foreach (var x in m.Children.OfType<GeometryModel3D>()) clickable[x] = b;
    }

    Model3DGroup Stick(Point c, AxisAngleRotation3D rx, AxisAngleRotation3D ry, TranslateTransform3D push)
    {
        var g = new Model3DGroup();
        g.Children.Add(Cylinder(c, 20, Front, Front + 26, Dark, Dark));
        var cap = Cylinder(c, G7Layout.StickR - 12, Front + 26, Front + 36, Rubber, Rubber);
        g.Children.Add(cap);
        var t = new Transform3DGroup();
        t.Children.Add(push);
        t.Children.Add(new RotateTransform3D(rx, P(c.X, c.Y, Front)));
        t.Children.Add(new RotateTransform3D(ry, P(c.X, c.Y, Front)));
        g.Transform = t;
        return g;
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
        if (e.ClickCount == 2) { camera.Position = new Point3D(0, 0, Home); SnapTo(ShowBack ? 180 : 0, 0); e.Handled = true; return; }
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
