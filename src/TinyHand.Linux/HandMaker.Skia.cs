using SkiaSharp;

namespace TinyHand;

/// <summary>Reading and composing with Skia (the Windows build uses WPF's imaging).</summary>
internal static partial class HandMaker
{
    public sealed record Result(SKImage Image, byte[] Png, uint Ink);

    public static Result Make(string path)
    {
        Pixels p;
        using (var codec = SKCodec.Create(path) ?? throw new Problem("That file isn't an image TinyHand can read."))
        {
            if (codec.Info.AlphaType == SKAlphaType.Opaque)
            {
                throw new Problem("The image needs a transparent background. Save it as a PNG with transparency.");
            }
            int w = codec.Info.Width, h = codec.Info.Height;
            if (w < 64 || h < 64)
            {
                throw new Problem("The image is too small. Use one at least 512 pixels tall.");
            }
            using var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul));
            if (codec.GetPixels(bitmap.Info, bitmap.GetPixels()) is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
            {
                throw new Problem("That file isn't an image TinyHand can read.");
            }
            p = new Pixels(w, h, bitmap.GetPixelSpan().ToArray());
        }
        Check(p);
        var composed = Compose(p) ?? throw new Problem("TinyHand couldn't put that hand on a stick.");
        using var png = composed.Encode(SKEncodedImageFormat.Png, 100);
        return new Result(composed, png.ToArray(), Ink(p));
    }

    /// <summary>Same layout as macOS: 1024×1536 canvas, hand top at 150, a dark rounded rod below.</summary>
    private static SKImage? Compose(Pixels p)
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
        double wristX = (BottomSpan(p, box).Center + 0.5) * scale;
        double originX = canvasW / 2.0 - wristX;
        double originTop = handTop - box.MinY * scale;
        double handBottom = handTop + bh * scale;

        double rodW = Math.Min(76, Math.Max(54, bw * scale * 0.18));
        double rodTop = handBottom - 30;
        const double rodBottom = 1462;
        var rod = SKRect.Create((float)(canvasW / 2.0 - rodW / 2), (float)rodTop, (float)rodW, (float)(rodBottom - rodTop));

        using var surface = SKSurface.Create(new SKImageInfo(canvasW, canvasH, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear();
        using var shader = SKShader.CreateLinearGradient(new SKPoint(rod.Left, 0), new SKPoint(rod.Right, 0),
            new SKColor[] { new(0, 0, 0), new(0x12, 0x12, 0x14), new(0x3A, 0x3A, 0x3E), new(0x12, 0x12, 0x14), new(0, 0, 0) },
            new[] { 0f, 0.22f, 0.45f, 0.75f, 1f }, SKShaderTileMode.Clamp);
        using var paint = new SKPaint { IsAntialias = true, Shader = shader };
        canvas.DrawRoundRect(rod, rod.Width / 2, rod.Width / 2, paint);

        using var source = SKImage.FromPixelCopy(new SKImageInfo(p.Width, p.Height, SKColorType.Bgra8888, SKAlphaType.Unpremul), p.Bgra, p.Width * 4);
        var sampling = scale < 1 ? new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear) : new SKSamplingOptions(SKCubicResampler.Mitchell);
        canvas.DrawImage(source, new SKRect(0, 0, p.Width, p.Height),
            SKRect.Create((float)originX, (float)originTop, (float)(p.Width * scale), (float)(p.Height * scale)), sampling);
        return surface.Snapshot();
    }
}
