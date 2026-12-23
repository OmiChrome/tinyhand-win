namespace TinyHand;

/// <summary>
/// A hand-on-a-stick image plus where its parts are, measured from the alpha channel.
/// All vertical positions are fractions of the image height from the top.
/// </summary>
internal sealed partial class HandAsset
{
    public required int Width { get; init; }
    public required int Height { get; init; }
    /// <summary>Premultiplied BGRA, top-down rows. The overlay drops it once the GPU has a copy.</summary>
    public byte[]? Pixels { get; set; }
    public string? FilePath { get; init; }

    /// <summary>Thumbnails only need ~128 px, so decode hand images at a quarter of their 1536 px height.</summary>
    private const int ThumbnailDecodeHeight = 384;

    public double Aspect { get; init; }
    public double HandTop { get; init; }
    public double Tip { get; init; }
    public double Wrist { get; init; }
    public double RodEnd { get; init; }
    public double TipX { get; init; }
    public double RodX { get; init; }
    public double HandMinX { get; init; }
    public double HandMaxX { get; init; }

    /// <summary>Full-resolution hand with pixels, for the overlay. Not cached: the GPU keeps the copy.</summary>
    public static HandAsset? Load(string name) => Decode(name, null);

    /// <summary>Reload pixels dropped after upload (e.g. after the graphics device was reset).</summary>
    public byte[]? ReloadPixels()
    {
        if (FilePath == null)
        {
            return null;
        }
        try
        {
            return ReadPbgra(FilePath, null).Pixels;
        }
        catch (Exception e)
        {
            Log.Write($"reload {FilePath} failed: {e.Message}");
            return null;
        }
    }

    public static string? FindFile(string name)
    {
        var custom = CustomHands.ImagePath(name);
        if (File.Exists(custom))
        {
            return custom;
        }
        return Paths.Asset($"{name}.png");
    }

    private static HandAsset? Decode(string name, int? decodeHeight)
    {
        var path = FindFile(name);
        if (path == null)
        {
            Log.Write($"hand image {name} not found");
            return null;
        }
        try
        {
            var (w, h, pixels) = ReadPbgra(path, decodeHeight);
            return Measure(w, h, pixels, path);
        }
        catch (Exception e)
        {
            Log.Write($"hand image {name} unreadable: {e.Message}");
            return null;
        }
    }

    private static HandAsset? Measure(int w, int h, byte[] pixels, string? path)
    {
        bool Solid(int x, int y) => pixels[(y * w + x) * 4 + 3] > 128;

        var counts = new int[h];
        for (int y = 0; y < h; y++)
        {
            int n = 0;
            for (int x = 0; x < w; x++)
            {
                if (Solid(x, y))
                {
                    n++;
                }
            }
            counts[y] = n;
        }

        double Center(int y)
        {
            int lo = -1, hi = -1;
            for (int x = 0; x < w; x++)
            {
                if (Solid(x, y))
                {
                    if (lo < 0)
                    {
                        lo = x;
                    }
                    hi = x;
                }
            }
            return lo < 0 ? 0.5 : (lo + hi) / 2.0 / w;
        }

        int top = Array.FindIndex(counts, c => c > 0);
        if (top < 0)
        {
            return null;
        }
        int searchEnd = Math.Min(h, top + (int)(0.45 * h));
        int maxW = 0;
        for (int y = top; y < searchEnd; y++)
        {
            maxW = Math.Max(maxW, counts[y]);
        }
        if (maxW == 0)
        {
            return null;
        }
        int fist = -1;
        for (int y = top; y < h; y++)
        {
            if (counts[y] > 0.6 * maxW)
            {
                fist = y;
                break;
            }
        }
        if (fist < 0)
        {
            return null;
        }
        int wrist = -1;
        for (int y = fist; y < h; y++)
        {
            if (counts[y] < 0.35 * maxW)
            {
                wrist = y;
                break;
            }
        }
        if (wrist < 0)
        {
            return null;
        }
        int rodW = counts[Math.Min(h - 1, wrist + h / 50)];
        int lastRow = Array.FindLastIndex(counts, c => c > 0);
        if (lastRow < 0)
        {
            lastRow = h - 1;
        }
        int from = Math.Min(h - 1, wrist + h / 33);
        int rodEnd = lastRow;
        for (int y = from; y < h; y++)
        {
            if (counts[y] > 1.8 * rodW)
            {
                rodEnd = y;
                break;
            }
        }

        int minX = w, maxX = 0;
        for (int y = top; y < wrist; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (Solid(x, y))
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                }
            }
        }

        double fh = h;
        return new HandAsset
        {
            Width = w,
            Height = h,
            Pixels = pixels,
            FilePath = path,
            Aspect = w / fh,
            HandTop = Math.Max(0, top - 0.004 * fh) / fh,
            Tip = top / fh,
            Wrist = wrist / fh,
            RodEnd = rodEnd / fh,
            TipX = Center(Math.Min(h - 1, top + h / 200)),
            RodX = Center((wrist + rodEnd) / 2),
            HandMinX = minX / (double)w,
            HandMaxX = maxX / (double)w,
        };
    }
}
