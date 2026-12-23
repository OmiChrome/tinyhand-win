using System.Numerics;
using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>
/// Which pixels need repainting: one horizontal span per 64 px band. The stick leans across a third
/// of the screen, so bands follow it closely where one bounding box would cover mostly nothing.
/// </summary>
internal sealed class Damage
{
    public const int Band = 64;

    private readonly int width;
    private readonly int height;
    private readonly int[] lo;
    private readonly int[] hi;

    public Damage(int width, int height)
    {
        this.width = width;
        this.height = height;
        int n = (height + Band - 1) / Band;
        lo = new int[n];
        hi = new int[n];
        Clear();
    }

    public void Clear()
    {
        Array.Fill(lo, int.MaxValue);
        Array.Fill(hi, 0);
    }

    public bool IsEmpty
    {
        get
        {
            for (int i = 0; i < lo.Length; i++)
            {
                if (hi[i] > lo[i])
                {
                    return false;
                }
            }
            return true;
        }
    }

    public void AddAll() => Add(new SKRect(0, 0, width, height));

    public void Add(Damage other)
    {
        for (int i = 0; i < lo.Length; i++)
        {
            lo[i] = Math.Min(lo[i], other.lo[i]);
            hi[i] = Math.Max(hi[i], other.hi[i]);
        }
    }

    public void Add(SKRect r)
    {
        if (r.Bottom <= 0 || r.Top >= height || r.Width <= 0 || r.Height <= 0)
        {
            return;
        }
        int first = Math.Max(0, (int)Math.Floor(r.Top) / Band);
        int last = Math.Min(lo.Length - 1, ((int)Math.Ceiling(r.Bottom) - 1) / Band);
        for (int i = first; i <= last; i++)
        {
            Extend(i, r.Left, r.Right);
        }
    }

    /// <summary>Add a convex shape, grown by <paramref name="margin"/> pixels.</summary>
    public void Add(ReadOnlySpan<Vector2> corners, float margin)
    {
        for (int c = 0; c < corners.Length; c++)
        {
            var a = corners[c];
            var b = corners[(c + 1) % corners.Length];
            if (a.Y > b.Y)
            {
                (a, b) = (b, a);
            }
            int first = Math.Max(0, (int)Math.Floor((a.Y - margin) / Band));
            int last = Math.Min(lo.Length - 1, (int)Math.Floor((b.Y + margin) / Band));
            for (int i = first; i <= last; i++)
            {
                float t0 = i * Band - margin, t1 = (i + 1) * Band + margin;
                float x0 = At(a, b, t0), x1 = At(a, b, t1);
                Extend(i, Math.Min(x0, x1) - margin, Math.Max(x0, x1) + margin);
            }
        }
    }

    private static float At(Vector2 a, Vector2 b, float y)
    {
        float h = b.Y - a.Y;
        return h < 0.001f ? (y <= a.Y ? a.X : b.X) : a.X + (b.X - a.X) * Math.Clamp((y - a.Y) / h, 0, 1);
    }

    private void Extend(int band, float left, float right)
    {
        // An edge past the side of the screen still counts, as the side: the shape reaches that far.
        lo[band] = Math.Min(lo[band], Math.Clamp((int)Math.Floor(left), 0, width));
        hi[band] = Math.Max(hi[band], Math.Clamp((int)Math.Ceiling(right), 0, width));
    }

    public IEnumerable<SKRectI> Rects()
    {
        for (int i = 0; i < lo.Length; i++)
        {
            if (hi[i] > lo[i])
            {
                yield return new SKRectI(lo[i], i * Band, hi[i], Math.Min(height, (i + 1) * Band));
            }
        }
    }
}
