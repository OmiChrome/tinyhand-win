using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyHand;

/// <summary>Reading and composing with WPF's imaging. The Linux build has its own HandMaker.Skia.cs.</summary>
internal static partial class HandMaker
{
    public sealed record Result(BitmapSource Image, byte[] Png, uint Ink);

    public static Result Make(string path)
    {
        BitmapSource frame;
        try
        {
            using var stream = File.OpenRead(path);
            frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        }
        catch
        {
            throw new Problem("That file isn't an image TinyHand can read.");
        }
        var p = Read(frame);
        Check(p);
        var composed = Compose(p) ?? throw new Problem("TinyHand couldn't put that hand on a stick.");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(composed));
        using var ms = new MemoryStream();
        encoder.Save(ms);
        return new Result(composed, ms.ToArray(), Ink(p));
    }

    private static Pixels Read(BitmapSource image)
    {
        var f = image.Format;
        bool hasAlpha = f == PixelFormats.Bgra32 || f == PixelFormats.Pbgra32 || f == PixelFormats.Rgba64 || f == PixelFormats.Prgba64
                        || f == PixelFormats.Rgba128Float || f == PixelFormats.Prgba128Float || f == PixelFormats.Indexed8
                        || f == PixelFormats.Indexed4 || f == PixelFormats.Indexed2 || f == PixelFormats.Indexed1;
        if (!hasAlpha)
        {
            throw new Problem("The image needs a transparent background. Save it as a PNG with transparency.");
        }
        int w = image.PixelWidth;
        int h = image.PixelHeight;
        if (w < 64 || h < 64)
        {
            throw new Problem("The image is too small. Use one at least 512 pixels tall.");
        }
        var bgra = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var data = new byte[w * h * 4];
        bgra.CopyPixels(data, w * 4, 0);
        return new Pixels(w, h, data);
    }

    /// <summary>Same layout as macOS: 1024×1536 canvas, hand top at 150, a dark rounded rod below.</summary>
    private static BitmapSource? Compose(Pixels p)
    {
        if (Bounds(p) is not { } box)
        {
            return null;
        }
        const int canvasW = 1024, canvasH = 1536;
        const double handTop = 150, handHeight = 560;
        double bw = box.MaxX - box.MinX + 1;
        double bh = box.MaxY - box.MinY + 1;
        double scale = Math.Min(handHeight / bh, 700 / bw);
        double drawW = p.Width * scale;
        double drawH = p.Height * scale;
        double wristX = (BottomSpan(p, box).Center + 0.5) * scale;
        double originX = canvasW / 2.0 - wristX;
        double originTop = handTop - box.MinY * scale;
        double handBottom = handTop + bh * scale;

        double rodW = Math.Min(76, Math.Max(54, bw * scale * 0.18));
        double rodTop = handBottom - 30;
        const double rodBottom = 1462;
        var rod = new Rect(canvasW / 2.0 - rodW / 2, rodTop, rodW, rodBottom - rodTop);
        var gradient = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0.5),
            EndPoint = new Point(1, 0.5),
            GradientStops =
            {
                new GradientStop(Color.FromRgb(0x00, 0x00, 0x00), 0),
                new GradientStop(Color.FromRgb(0x12, 0x12, 0x14), 0.22),
                new GradientStop(Color.FromRgb(0x3A, 0x3A, 0x3E), 0.45),
                new GradientStop(Color.FromRgb(0x12, 0x12, 0x14), 0.75),
                new GradientStop(Color.FromRgb(0x00, 0x00, 0x00), 1),
            },
        };
        var source = BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Bgra32, null, p.Bgra, p.Width * 4);

        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(gradient, null, rod, rodW / 2, rodW / 2);
            RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
            dc.DrawImage(source, new Rect(originX, originTop, drawW, drawH));
        }
        var bitmap = new RenderTargetBitmap(canvasW, canvasH, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        bitmap.Freeze();
        return bitmap;
    }
}
