using System.Numerics;
using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>
/// Draws the hand on its stick, its shadow, and the laser dot. The image is scaled once to about
/// its size on screen and the shadow is blurred once, so a frame is only a few rotated copies.
/// </summary>
internal sealed class HandPainter : IDisposable
{
    private const int ShadowShrink = 4;
    private const int ShadowSteps = 6;

    private HandAsset? asset;
    private SKImage? full;
    private SKImage? display;
    private readonly SKImage?[] shadows = new SKImage?[ShadowSteps];
    private double shadowKey;
    private readonly SKPaint paint = new();

    public HandAsset? Asset
    {
        get => asset;
        set
        {
            Dispose();
            asset = value;
            if (value?.Pixels is { } pixels)
            {
                full = SKImage.FromPixelCopy(new SKImageInfo(value.Width, value.Height, SKColorType.Bgra8888, SKAlphaType.Premul),
                    pixels, value.Width * 4);
                value.Pixels = null;
            }
        }
    }

    public struct Pose
    {
        public double Rotation, RodLength, HandLength, Width, Lift, Press;
        public Vector2 Grip; // y-down pixels
        public bool Shadow;
    }

    private static SKMatrix Matrix(HandAsset a, in Pose p, Vector2 offset)
    {
        float anchorX = (float)(a.RodX * p.Width);
        float total = (float)(p.RodLength + p.HandLength);
        // The y-up rotation about the grip becomes a rotation by the opposite angle in y-down pixels.
        return SKMatrix.CreateTranslation(-anchorX, -total)
            .PostConcat(SKMatrix.CreateRotation((float)-p.Rotation))
            .PostConcat(SKMatrix.CreateTranslation(p.Grip.X + offset.X, p.Grip.Y + offset.Y));
    }

    private static Vector2 ShadowOffset(in Pose p) => new((float)(p.Lift * 0.6), (float)p.Lift);
    private static double ShadowRadius(in Pose p) => Math.Max(1, p.Lift * 0.35) + 5 * p.Press;

    public void AddDamage(in Pose p, Damage damage)
    {
        if (asset is not { } a)
        {
            return;
        }
        void Quad(in Pose pose, Vector2 offset, float margin)
        {
            var m = Matrix(a, pose, offset);
            float total = (float)(pose.RodLength + pose.HandLength), w = (float)pose.Width;
            Span<Vector2> corners = stackalloc Vector2[4];
            corners[0] = Map(m, 0, 0);
            corners[1] = Map(m, w, 0);
            corners[2] = Map(m, w, total);
            corners[3] = Map(m, 0, total);
            damage.Add(corners, margin);
        }
        Quad(p, default, 2);
        if (p.Shadow)
        {
            Quad(p, ShadowOffset(p), (float)(ShadowRadius(p) * 1.6) + ShadowShrink + 2);
        }
    }

    private static Vector2 Map(SKMatrix m, float x, float y)
    {
        var p = m.MapPoint(x, y);
        return new Vector2(p.X, p.Y);
    }

    /// <summary>Call once per frame before Draw: makes the cached copies for this size.</summary>
    public void Prepare(in Pose p, double restHand, double restLift)
    {
        if (asset is not { } a || full == null)
        {
            return;
        }
        // Like the Windows app: a copy scaled well once, in 64 px steps, then cheap sampling each frame.
        const int step = 64;
        double restHeight = restHand / (a.Wrist - a.HandTop);
        int needed = ((int)Math.Ceiling(restHeight) + step - 1) / step * step;
        int height = needed >= a.Height * 9 / 10 ? a.Height : Math.Max(step, needed);
        if (display == null || display.Height != height)
        {
            if (display != full)
            {
                display?.Dispose();
            }
            display = height == a.Height ? full : Downscale(full, Math.Max(1, (int)Math.Round((double)a.Width * height / a.Height)), height);
            ClearShadows();
        }
        if (shadowKey != restLift)
        {
            shadowKey = restLift;
            ClearShadows();
        }
        if (p.Shadow)
        {
            int i = ShadowIndex(p.Press);
            shadows[i] ??= MakeShadow(restLift, i / (double)(ShadowSteps - 1));
        }
    }

    private static int ShadowIndex(double press) => (int)Math.Round(Math.Clamp(press, 0, 1) * (ShadowSteps - 1));

    /// <summary>Halve until close, then finish with a cubic filter, so thin details survive.</summary>
    internal static SKImage Downscale(SKImage source, int width, int height)
    {
        var current = source;
        while (current.Height >= height * 2)
        {
            var next = Resize(current, Math.Max(1, current.Width / 2), current.Height / 2, new SKSamplingOptions(SKFilterMode.Linear));
            if (current != source)
            {
                current.Dispose();
            }
            current = next;
        }
        var result = Resize(current, width, height, new SKSamplingOptions(SKCubicResampler.Mitchell));
        if (current != source)
        {
            current.Dispose();
        }
        return result;
    }

    private static SKImage Resize(SKImage source, int width, int height, SKSamplingOptions sampling)
    {
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear();
        surface.Canvas.DrawImage(source, new SKRect(0, 0, source.Width, source.Height), new SKRect(0, 0, width, height), sampling);
        return surface.Snapshot();
    }

    private int shadowPad;

    /// <summary>The whole image's silhouette, blurred for one stage of the press.</summary>
    private SKImage MakeShadow(double restLift, double press)
    {
        double lift = restLift * (1 - 0.8 * press);
        double sigma = (Math.Max(1, lift * 0.35) + 5 * press) / 2 / ShadowShrink;
        shadowPad = (int)Math.Ceiling(restLift * 0.35 * 1.6 / ShadowShrink) + 6;
        int w = display!.Width / ShadowShrink, h = display.Height / ShadowShrink;
        using var surface = SKSurface.Create(new SKImageInfo(w + 2 * shadowPad, h + 2 * shadowPad, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear();
        using var filter = SKImageFilter.CreateBlur((float)sigma, (float)sigma);
        using var black = SKColorFilter.CreateBlendMode(SKColors.Black, SKBlendMode.SrcIn);
        using var p = new SKPaint { ImageFilter = filter, ColorFilter = black };
        surface.Canvas.DrawImage(display, new SKRect(0, 0, display.Width, display.Height),
            new SKRect(shadowPad, shadowPad, shadowPad + w, shadowPad + h),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), p);
        return surface.Snapshot();
    }

    public void DrawShadow(SKCanvas canvas, in Pose p)
    {
        if (asset is not { } a || !p.Shadow || shadows[ShadowIndex(p.Press)] is not { } shadow)
        {
            return;
        }
        paint.Color = SKColors.Black.WithAlpha((byte)((0.26 + 0.02 * p.Press) * 255));
        Draw(canvas, a, p, shadow, ShadowOffset(p), shadowPad);
        paint.Color = SKColors.Black;
    }

    public void DrawHand(SKCanvas canvas, in Pose p)
    {
        if (asset is { } a && display != null)
        {
            Draw(canvas, a, p, display, default, 0);
        }
    }

    /// <summary>
    /// Two copies: the hand at its size and the stick stretched to reach the bottom. Not antialiased:
    /// the images fade out by themselves and hard edges meet without a seam.
    /// </summary>
    private void Draw(SKCanvas canvas, HandAsset a, in Pose p, SKImage image, Vector2 offset, int pad)
    {
        canvas.Save();
        canvas.Concat(Matrix(a, p, offset));
        float iw = image.Width - 2 * pad, ih = image.Height - 2 * pad;
        float w = (float)p.Width, hand = (float)p.HandLength, total = (float)(p.RodLength + p.HandLength);
        float padX = pad * w / iw;
        double handScale = p.HandLength / ((a.Wrist - a.HandTop) * ih);
        float top = pad + (float)(a.HandTop * ih), wrist = pad + (float)(a.Wrist * ih), end = pad + (float)(a.RodEnd * ih);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear);
        canvas.DrawImage(image, new SKRect(0, wrist, image.Width, end), new SKRect(-padX, hand, w + padX, total), sampling, paint);
        canvas.DrawImage(image, new SKRect(0, top - pad, image.Width, wrist), new SKRect(-padX, (float)(-pad * handScale), w + padX, hand), sampling, paint);
        canvas.Restore();
    }

    // ---- Laser ---------------------------------------------------------------------------

    public static float LaserReach(double radius) => (float)(radius * 6);

    public static void DrawLaser(SKCanvas canvas, Vector2 at, double radius, double press, bool glow)
    {
        using var p = new SKPaint { IsAntialias = true, Color = new SKColor(255, 41, 31) };
        if (glow)
        {
            using var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, (float)(radius * (2.2 + press) / 2));
            p.MaskFilter = blur;
            canvas.DrawCircle(at.X, at.Y, (float)radius, p);
            p.MaskFilter = null;
        }
        canvas.DrawCircle(at.X, at.Y, (float)radius, p);
        p.Color = new SKColor(255, 219, 209, 242);
        canvas.DrawCircle(at.X, at.Y, (float)(radius * 0.45), p);
    }

    private void ClearShadows()
    {
        for (int i = 0; i < shadows.Length; i++)
        {
            shadows[i]?.Dispose();
            shadows[i] = null;
        }
    }

    public void Dispose()
    {
        ClearShadows();
        if (display != full)
        {
            display?.Dispose();
        }
        display = null;
        full?.Dispose();
        full = null;
        asset = null;
    }
}
