using SkiaSharp;

namespace TinyHand;

/// <summary>Decoding and thumbnails with Skia (the Windows build uses WPF's imaging).</summary>
internal sealed partial class HandAsset
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, SKImage> Thumbnails = new();
    private static readonly Dictionary<string, Avalonia.Media.Imaging.Bitmap> Bitmaps = new();

    public static void Forget(string name)
    {
        lock (Gate)
        {
            // Not disposed: the toolbar or a settings page may still be showing it.
            Thumbnails.Remove(name);
            Bitmaps.Remove(name);
        }
    }

    /// <summary>The hand cropped to a 128 px square (cached). Any thread.</summary>
    public static SKImage? Thumbnail(string name)
    {
        lock (Gate)
        {
            if (Thumbnails.TryGetValue(name, out var hit))
            {
                return hit;
            }
        }
        var thumb = Decode(name, ThumbnailDecodeHeight)?.MakeThumbnail();
        if (thumb == null)
        {
            return null;
        }
        lock (Gate)
        {
            return Thumbnails.TryAdd(name, thumb) ? thumb : Thumbnails[name];
        }
    }

    /// <summary>The same thumbnail for the settings window.</summary>
    public static Avalonia.Media.Imaging.Bitmap? ThumbnailBitmap(string name)
    {
        lock (Gate)
        {
            if (Bitmaps.TryGetValue(name, out var hit))
            {
                return hit;
            }
        }
        if (Thumbnail(name) is not { } image)
        {
            return null;
        }
        var bitmap = ToBitmap(image);
        lock (Gate)
        {
            Bitmaps[name] = bitmap;
        }
        return bitmap;
    }

    public static Avalonia.Media.Imaging.Bitmap ToBitmap(SKImage image)
    {
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
        return new Avalonia.Media.Imaging.Bitmap(new MemoryStream(data.ToArray()));
    }

    /// <summary>Build thumbnails in the background, then run <paramref name="done"/> on the UI thread.</summary>
    public static void PreloadThumbnails(IEnumerable<string> names, Action? done = null)
    {
        var list = names.ToList();
        Task.Run(() =>
        {
            foreach (var name in list)
            {
                try
                {
                    Thumbnail(name);
                }
                catch (Exception e)
                {
                    Log.Write($"thumbnail {name} failed: {e.Message}");
                }
            }
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (done != null)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(done);
            }
        });
    }

    private SKImage MakeThumbnail()
    {
        double h = Height;
        double w = Width;
        double handW = (HandMaxX - HandMinX) * w;
        double handH = (Wrist - HandTop) * h;
        double side = Math.Max(handW, handH) * 1.06;
        double cx = (HandMinX + HandMaxX) / 2 * w;
        double cy = (HandTop + Wrist) / 2 * h;
        const int px = 128;
        using var full = SKImage.FromPixelCopy(new SKImageInfo(Width, Height, SKColorType.Bgra8888, SKAlphaType.Premul), Pixels!, Width * 4);
        using var surface = SKSurface.Create(new SKImageInfo(px, px, SKColorType.Bgra8888, SKAlphaType.Premul));
        surface.Canvas.Clear();
        var crop = new SKRect((float)(cx - side / 2), (float)(cy - side / 2), (float)(cx + side / 2), (float)(cy + side / 2));
        surface.Canvas.DrawImage(full, crop, new SKRect(0, 0, px, px), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));
        return surface.Snapshot();
    }

    public static (int Width, int Height, byte[] Pixels) ReadPbgra(string path, int? decodeHeight)
    {
        using var codec = SKCodec.Create(path) ?? throw new InvalidDataException("not an image");
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var bitmap = new SKBitmap(info);
        var result = codec.GetPixels(info, bitmap.GetPixels());
        if (result is not (SKCodecResult.Success or SKCodecResult.IncompleteInput))
        {
            throw new InvalidDataException($"image decode: {result}");
        }
        if (decodeHeight is not { } dh || dh >= info.Height)
        {
            return (info.Width, info.Height, bitmap.GetPixelSpan().ToArray());
        }
        using var image = SKImage.FromPixels(bitmap.PeekPixels());
        using var small = Overlay.HandPainter.Downscale(image, Math.Max(1, (int)Math.Round((double)info.Width * dh / info.Height)), dh);
        using var pixmap = small.PeekPixels();
        var pixels = new byte[small.Width * small.Height * 4];
        for (int y = 0; y < small.Height; y++)
        {
            pixmap.GetPixelSpan().Slice(y * pixmap.RowBytes, small.Width * 4).CopyTo(pixels.AsSpan(y * small.Width * 4));
        }
        return (small.Width, small.Height, pixels);
    }
}
