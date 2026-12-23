using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace TinyHand;

/// <summary>Decoding and thumbnails with WPF's imaging. The Linux build has its own HandAsset.Skia.cs.</summary>
internal sealed partial class HandAsset
{
    private static readonly object Gate = new();
    private static readonly Dictionary<string, ImageSource> Thumbnails = new();

    public static void Forget(string name)
    {
        lock (Gate)
        {
            Thumbnails.Remove(name);
        }
    }

    public static ImageSource? CachedThumbnail(string name)
    {
        lock (Gate)
        {
            return Thumbnails.GetValueOrDefault(name);
        }
    }

    public static ImageSource? Thumbnail(string name)
    {
        if (CachedThumbnail(name) is { } hit)
        {
            return hit;
        }
        var thumb = Decode(name, ThumbnailDecodeHeight)?.MakeThumbnail();
        if (thumb != null)
        {
            lock (Gate)
            {
                Thumbnails[name] = thumb;
            }
        }
        return thumb;
    }

    /// <summary>Build thumbnails in the background; <paramref name="done"/> runs on the calling dispatcher.</summary>
    public static void PreloadThumbnails(IEnumerable<string> names, Action? done = null)
    {
        var missing = names.Where(n => CachedThumbnail(n) == null).ToList();
        var dispatcher = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        if (missing.Count == 0)
        {
            done?.Invoke();
            return;
        }
        Task.Run(() =>
        {
            foreach (var name in missing)
            {
                try
                {
                    var thumb = Decode(name, ThumbnailDecodeHeight)?.MakeThumbnail();
                    if (thumb != null)
                    {
                        lock (Gate)
                        {
                            Thumbnails.TryAdd(name, thumb);
                        }
                    }
                }
                catch (Exception e)
                {
                    Log.Write($"thumbnail {name} failed: {e.Message}");
                }
            }
            // Decoding left large temporary buffers behind; give the memory back.
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            if (done != null)
            {
                dispatcher.BeginInvoke(done);
            }
        });
    }

    private ImageSource MakeThumbnail()
    {
        double h = Height;
        double w = Width;
        double handW = (HandMaxX - HandMinX) * w;
        double handH = (Wrist - HandTop) * h;
        double side = Math.Max(handW, handH) * 1.06;
        double cx = (HandMinX + HandMaxX) / 2 * w;
        double cy = (HandTop + Wrist) / 2 * h;
        var rect = Rect.Intersect(new Rect(cx - side / 2, cy - side / 2, side, side), new Rect(0, 0, w, h));

        var full = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Pbgra32, null, Pixels!, Width * 4);
        var cropped = new CroppedBitmap(full, new Int32Rect((int)rect.X, (int)rect.Y, (int)rect.Width, (int)rect.Height));
        const double px = 128;
        var scaled = new TransformedBitmap(cropped, new ScaleTransform(px / cropped.PixelWidth, px / cropped.PixelHeight));
        // Render once so the thumbnail doesn't keep the full-size pixels alive.
        var small = new WriteableBitmap(scaled);
        small.Freeze();
        return small;
    }

    public static (int Width, int Height, byte[] Pixels) ReadPbgra(string path, int? decodeHeight)
    {
        using var stream = File.OpenRead(path);
        BitmapSource frame;
        if (decodeHeight is { } dh)
        {
            // WIC scales while decoding, so the full-size image never exists in memory.
            var image = new BitmapImage();
            image.BeginInit();
            image.StreamSource = stream;
            image.DecodePixelHeight = dh;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            image.EndInit();
            frame = image;
        }
        else
        {
            frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
        }
        var converted = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
        int w = converted.PixelWidth;
        int h = converted.PixelHeight;
        var pixels = new byte[w * h * 4];
        converted.CopyPixels(pixels, w * 4, 0);
        return (w, h, pixels);
    }
}
