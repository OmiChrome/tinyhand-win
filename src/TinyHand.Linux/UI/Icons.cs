using SkiaSharp;

namespace TinyHand.UI;

/// <summary>
/// Line icons (24×24, 2 px round strokes) shared by the toolbar and the settings window.
/// Windows uses the Segoe Fluent Icons font, which doesn't exist here; these are from Lucide (ISC license).
/// </summary>
internal static class Icons
{
    private const string Speaker = "M11 4.702a.705.705 0 0 0-1.203-.498L6.413 7.587A1.4 1.4 0 0 1 5.416 8H3a1 1 0 0 0-1 1v6a1 1 0 0 0 1 1h2.416a1.4 1.4 0 0 1 .997.413l3.383 3.384A.705.705 0 0 0 11 19.298z";
    public const string Volume = Speaker + "M16 9a5 5 0 0 1 0 6M19.364 18.364a9 9 0 0 0 0-12.728";
    public const string Mute = Speaker + "M22 9l-6 6M16 9l6 6";
    public const string Close = "M18 6L6 18M6 6l12 12";
    public const string Add = "M5 12h14M12 5v14";
    public const string Settings = "M21 4h-7M10 4H3M21 12h-9M8 12H3M21 20h-5M12 20H3M14 2v4M8 10v4M16 18v4";
    public const string Hand = "M22 14a8 8 0 0 1-8 8M18 11v-1a2 2 0 0 0-2-2a2 2 0 0 0-2 2M14 10V9a2 2 0 0 0-2-2a2 2 0 0 0-2 2v1M10 9.5V4a2 2 0 0 0-2-2a2 2 0 0 0-2 2v10M18 11a2 2 0 1 1 4 0v3a8 8 0 0 1-8 8h-2c-2.8 0-4.5-.86-5.99-2.34l-3.6-3.6a2 2 0 0 1 2.83-2.82L7 15";
    public const string Sparkle = "M9.937 15.5A2 2 0 0 0 8.5 14.063l-6.135-1.582a.5.5 0 0 1 0-.962L8.5 9.936A2 2 0 0 0 9.937 8.5l1.582-6.135a.5.5 0 0 1 .963 0L14.063 8.5A2 2 0 0 0 15.5 9.937l6.135 1.581a.5.5 0 0 1 0 .964L15.5 14.063a2 2 0 0 0-1.437 1.437l-1.582 6.135a.5.5 0 0 1-.963 0z";
    public const string Pen = "M21.174 6.812a1 1 0 0 0-3.986-3.987L3.842 16.174a2 2 0 0 0-.5.83l-1.321 4.352a.5.5 0 0 0 .623.622l4.353-1.32a2 2 0 0 0 .83-.497zM15 5l4 4";
    public const string Info = "M12 2a10 10 0 1 0 0 20a10 10 0 1 0 0-20zM12 16v-4M12 8h.01";
    public const string OpenExternal = "M15 3h6v6M10 14L21 3M18 13v6a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2h6";
    public const string Copy = "M10 8h10a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H10a2 2 0 0 1-2-2V10a2 2 0 0 1 2-2zM4 16c-1.1 0-2-.9-2-2V4c0-1.1.9-2 2-2h10c1.1 0 2 .9 2 2";
    public const string Check = "M20 6L9 17l-5-5";
    public const string Warning = "M21.73 18l-8-14a2 2 0 0 0-3.48 0l-8 14A2 2 0 0 0 4 21h16a2 2 0 0 0 1.73-3zM12 9v4M12 17h.01";
    public const string Download = "M12 15V3M21 15v4a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2v-4M7 10l5 5l5-5";
    public const string Wave = "M2 10v3M6 6v11M10 3v18M14 8v7M18 5v13M22 10v3";

    public static void Draw(SKCanvas canvas, string icon, SKPoint center, float size, SKColor color)
    {
        using var path = SKPath.ParseSvgPathData(icon);
        using var paint = new SKPaint
        {
            IsAntialias = true,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            Color = color,
        };
        canvas.Save();
        canvas.Translate(center.X - size / 2, center.Y - size / 2);
        canvas.Scale(size / 24);
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    public static SKColor ToSkia(this Rgb c) => new(c.R, c.G, c.B);

    /// <summary>A glossy colour dot; null draws the six-colour pie used for "match the pointer". 64 units wide.</summary>
    public static void DrawInkDot(SKCanvas canvas, Rgb? color, SKPoint center, float size)
    {
        const float r = 13;
        using var p = new SKPaint { IsAntialias = true };
        canvas.Save();
        canvas.Translate(center.X, center.Y);
        canvas.Scale(size / 64);
        p.Color = new SKColor(0, 0, 0, 0x59);
        canvas.DrawCircle(0, 1, r + 1.5f, p);
        if (color is { } c)
        {
            p.Color = c.ToSkia();
            canvas.DrawCircle(0, 0, r, p);
            p.Color = new SKColor(255, 255, 255, 0x59);
            canvas.DrawOval(-r * 0.2f, -r * 0.4f, r * 0.35f, r * 0.25f, p);
        }
        else
        {
            uint[] pie = { 0xFF3B30, 0xFF9500, 0xFFCC00, 0x34C759, 0x007AFF, 0xAF52DE };
            for (int i = 0; i < 6; i++)
            {
                p.Color = new Rgb(pie[i]).ToSkia();
                canvas.DrawArc(new SKRect(-r, -r, r, r), i * 60 - 90, 60, true, p);
            }
        }
        canvas.Restore();
    }

    /// <summary>The laser pointer's icon: a red dot with a soft glow.</summary>
    public static void DrawLaser(SKCanvas canvas, SKPoint center, float size)
    {
        canvas.Save();
        canvas.Translate(center.X, center.Y);
        canvas.Scale(size / 64);
        using (var glow = SKShader.CreateRadialGradient(new SKPoint(0, 0), 18,
                   new[] { new SKColor(0xFF, 0x29, 0x1F, 0x8C), new SKColor(0xFF, 0x29, 0x1F, 0) }, SKShaderTileMode.Clamp))
        {
            using var g = new SKPaint { IsAntialias = true, Shader = glow };
            canvas.DrawCircle(0, 0, 18, g);
        }
        using var p = new SKPaint { IsAntialias = true, Color = new SKColor(0xFF, 0x29, 0x1F) };
        canvas.DrawCircle(0, 0, 7, p);
        p.Color = new SKColor(0xFF, 0xDB, 0xD1, 0xF2);
        canvas.DrawCircle(0, 0, 3, p);
        canvas.Restore();
    }

    public static void DrawPointer(SKCanvas canvas, PointerStyle style, SKPoint center, float size)
    {
        if (style.AssetName is not { } name)
        {
            DrawLaser(canvas, center, size);
        }
        else if (HandAsset.Thumbnail(name) is { } thumb)
        {
            canvas.DrawImage(thumb, new SKRect(0, 0, thumb.Width, thumb.Height),
                new SKRect(center.X - size / 2, center.Y - size / 2, center.X + size / 2, center.Y + size / 2),
                new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        }
    }

    // ---- For the settings window -------------------------------------------------------------

    private static Avalonia.Media.Imaging.Bitmap Bitmap(Action<SKCanvas, SKPoint, float> draw)
    {
        const int px = 128;
        using var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear();
        draw(surface.Canvas, new SKPoint(px / 2f, px / 2f), px);
        using var image = surface.Snapshot();
        return HandAsset.ToBitmap(image);
    }

    private static Avalonia.Media.Imaging.Bitmap? laser;
    private static Avalonia.Media.Imaging.Bitmap? app;

    public static Avalonia.Media.Imaging.Bitmap InkDot(Rgb? color) => Bitmap((c, at, size) => DrawInkDot(c, color, at, size));

    public static Avalonia.Media.Imaging.Bitmap? For(PointerStyle style) =>
        style.AssetName is { } name ? HandAsset.ThumbnailBitmap(name) : laser ??= Bitmap(DrawLaser);

    public static Avalonia.Media.Imaging.Bitmap? AppIcon =>
        app ??= Paths.Asset("AppIcon.png") is { } path ? new Avalonia.Media.Imaging.Bitmap(path) : null;
}
