using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

// Draws the GameSir Macros icon. Each size is drawn on its own (not scaled down from 256 px): the small ones have
// fewer and thicker details, so the tray and the taskbar stay sharp.
static class IconGen
{
    static readonly int[] Sizes = { 16, 20, 24, 32, 40, 48, 64, 128, 256 };

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "preview") { Preview(args[1]); return 0; }
        var target = args.Length == 1 ? args[0] : Path.Combine("src", "GameSirMacros.App", "Assets", "app.ico");
        WriteIco(target);
        // the window header shows this one
        File.WriteAllBytes(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(target))!, "app-64.png"), Png(Render(64)));
        Console.WriteLine($"{Path.GetFullPath(target)} ({new FileInfo(target).Length} bytes)");
        return 0;
    }

    static Color C(uint argb) => Color.FromArgb((byte)(argb >> 24), (byte)(argb >> 16), (byte)(argb >> 8), (byte)argb);
    static LinearGradientBrush Down(uint a, uint b, double angle = 90) => new(C(a), C(b), angle);

    // Controller outline in a 862×600 space, the same proportions as the one drawn in the app.
    const string Body =
        "M 120,62 C 200,34 330,32 431,32 C 532,32 662,34 742,62 C 790,82 802,112 814,152 C 842,262 862,402 860,482 " +
        "C 858,560 800,592 745,572 C 700,554 660,482 620,452 C 590,432 560,427 520,427 L 342,427 C 302,427 272,432 242,452 " +
        "C 202,482 162,554 117,572 C 62,592 4,560 2,482 C 0,402 20,262 48,152 C 60,112 72,82 120,62 Z";

    static void Draw(DrawingContext dc, int size)
    {
        double s = size / 256.0;
        bool tiny = size <= 24, small = size <= 48;
        dc.PushTransform(new ScaleTransform(s, s));

        // tile: G7 Pro red, lit from the top left; almost edge to edge when small
        double m = tiny ? 0 : 8, r = tiny ? 52 : 56;
        var tile = new Rect(m, m, 256 - 2 * m, 256 - 2 * m);
        dc.DrawRoundedRectangle(new LinearGradientBrush(new GradientStopCollection
        {
            new(C(0xFFFF5A5F), 0), new(C(0xFFE5323B), 0.45), new(C(0xFF9E1020), 1),
        }, new Point(0.1, 0), new Point(0.9, 1)), null, tile, r, r);
        if (!small)
        {
            var glow = new RadialGradientBrush(C(0x30FFFFFF), C(0x00FFFFFF)) { Center = new Point(0.25, 0.05), GradientOrigin = new Point(0.25, 0.05), RadiusX = 0.8, RadiusY = 0.6 };
            dc.DrawRoundedRectangle(glow, null, tile, r, r);
            dc.DrawRoundedRectangle(null, new Pen(Down(0x66FFFFFF, 0x10FFFFFF), 2), new Rect(m + 1, m + 1, tile.Width - 2, tile.Height - 2), r - 1, r - 1);
        }

        // controller
        double w = tiny ? 224 : small ? 204 : 188, k = w / 862, h = 600 * k;
        double x = (256 - w) / 2, y = (256 - h) / 2 + (tiny ? 2 : 4);
        var body = Geometry.Parse(Body).Clone();
        body.Transform = new MatrixTransform(k, 0, 0, k, x, y);

        Point P(double px, double py) => new(x + px * k, y + py * k);
        // cut-outs: D-pad (left) and "play" (right): a controller that plays macros
        double arm = tiny ? 104 : 88, th = tiny ? 40 : 30, rr = tiny ? 6 : 10;
        Geometry Bar(double cx, double cy, double hw, double hh) => new RectangleGeometry(new Rect(P(cx - hw, cy - hh), P(cx + hw, cy + hh)), rr * k, rr * k);
        double lx = tiny ? 250 : 246, ly = 222, rx = tiny ? 622 : 622;
        var pad = Geometry.Combine(Bar(lx, ly, arm, th), Bar(lx, ly, th, arm), GeometryCombineMode.Union, null);
        double t = tiny ? 104 : 88;
        var play = new StreamGeometry();
        using (var g = play.Open())
        {
            g.BeginFigure(P(rx - t * 0.62, ly - t), true, true);
            g.LineTo(P(rx + t, ly), true, true);
            g.LineTo(P(rx - t * 0.62, ly + t), true, true);
        }
        Geometry playRound = tiny ? play : Geometry.Combine(play, play.GetWidenedPathGeometry(new Pen(Brushes.Black, 22 * k) { LineJoin = PenLineJoin.Round }), GeometryCombineMode.Union, null);
        var shape = Geometry.Combine(Geometry.Combine(body, pad, GeometryCombineMode.Exclude, null), playRound, GeometryCombineMode.Exclude, null);

        if (!small)
        {
            // soft shadow: a few stacked, slightly larger and lower copies
            for (int i = 6; i >= 1; i--)
            {
                dc.PushTransform(new TranslateTransform(0, 3 + i));
                dc.DrawGeometry(new SolidColorBrush(C(0x0E3A0008)), new Pen(new SolidColorBrush(C(0x0E3A0008)), i * 2) { LineJoin = PenLineJoin.Round }, body);
                dc.Pop();
            }
        }
        dc.DrawGeometry(small ? Brushes.White : Down(0xFFFFFFFF, 0xFFE9DEE0), null, shape);
        dc.Pop();
    }

    static BitmapSource Render(int size)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen()) Draw(dc, size);
        // 4× supersampling, then an averaged reduction: cleaner curves than WPF's own edge smoothing at 16 px
        const int ss = 4;
        var big = new RenderTargetBitmap(size * ss, size * ss, 96 * ss, 96 * ss, PixelFormats.Pbgra32);
        big.Render(dv);
        int bw = size * ss, stride = bw * 4;
        var src = new byte[stride * bw];
        big.CopyPixels(src, stride, 0);
        var dst = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
                for (int c = 0; c < 4; c++)
                {
                    int sum = 0;
                    for (int j = 0; j < ss; j++) for (int i = 0; i < ss; i++) sum += src[(y * ss + j) * stride + (x * ss + i) * 4 + c];
                    dst[(y * size + x) * 4 + c] = (byte)((sum + ss * ss / 2) / (ss * ss));
                }
        return BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, dst, size * 4);
    }

    static byte[] Png(BitmapSource b)
    {
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(b));
        using var ms = new MemoryStream();
        enc.Save(ms);
        return ms.ToArray();
    }

    /// <summary>32-bit DIB entry (straight alpha, bottom-up, plus the 1-bit mask): the form every Windows component reads.</summary>
    static byte[] Dib(BitmapSource b)
    {
        int n = b.PixelWidth, stride = n * 4, maskStride = (n + 31) / 32 * 4;
        var px = new byte[stride * n];
        new FormatConvertedBitmap(b, PixelFormats.Bgra32, null, 0).CopyPixels(px, stride, 0);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32); w.Write(0);
        w.Write(stride * n + maskStride * n); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = n - 1; y >= 0; y--) w.Write(px, y * stride, stride);
        for (int y = n - 1; y >= 0; y--)
        {
            var row = new byte[maskStride];
            for (int x = 0; x < n; x++) if (px[y * stride + x * 4 + 3] == 0) row[x / 8] |= (byte)(0x80 >> (x % 8));
            w.Write(row);
        }
        w.Flush();
        return ms.ToArray();
    }

    static void WriteIco(string path)
    {
        var images = Sizes.Select(n => n >= 128 ? Png(Render(n)) : Dib(Render(n))).ToArray();
        using var f = File.Create(path);
        using var w = new BinaryWriter(f);
        w.Write((short)0); w.Write((short)1); w.Write((short)images.Length);
        int offset = 6 + 16 * images.Length;
        for (int i = 0; i < images.Length; i++)
        {
            byte n = (byte)(Sizes[i] == 256 ? 0 : Sizes[i]);
            w.Write(n); w.Write(n); w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
            w.Write(images[i].Length); w.Write(offset);
            offset += images[i].Length;
        }
        foreach (var i in images) w.Write(i);
    }

    /// <summary>All sizes on a dark and a light background, small ones also enlarged 6×.</summary>
    static void Preview(string dir)
    {
        Directory.CreateDirectory(dir);
        File.WriteAllBytes(Path.Combine(dir, "icone-256.png"), Png(Render(256)));
        var dv = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(dv, BitmapScalingMode.NearestNeighbor);
        using (var dc = dv.RenderOpen())
            for (int row = 0; row < 2; row++)
            {
                dc.DrawRectangle(new SolidColorBrush(row == 0 ? C(0xFF202020) : C(0xFFF3F3F3)), null, new Rect(0, row * 420, 1040, 420));
                double x = 20;
                foreach (var n in new[] { 256, 128, 64, 48, 40, 32, 24, 20, 16 }) { dc.DrawImage(Render(n), new Rect(x, row * 420 + 20, n, n)); x += n + 20; }
                x = 300;
                foreach (var n in new[] { 16, 20, 24, 32 }) { dc.DrawImage(Render(n), new Rect(x, row * 420 + 200, n * 6, n * 6)); x += n * 6 + 20; }
            }
        var rtb = new RenderTargetBitmap(1040, 840, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        File.WriteAllBytes(Path.Combine(dir, "icone-tamanhos.png"), Png(rtb));
    }
}
