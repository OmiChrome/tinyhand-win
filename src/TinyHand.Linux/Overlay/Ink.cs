using System.Numerics;
using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>Strokes drawn with the pointer, in overlay pixels. The Skia twin of the Windows Ink.cs.</summary>
internal sealed class Ink
{
    private sealed class Stroke
    {
        public readonly List<Vector2> Points = new();
        public required SKColor Color;
        public required float Width;
        public SKPath? Path;
        public SKRect Bounds;
        public double? EndedAt;
        public bool Dirty = true;
        public float Opacity = 1;
    }

    private const double FadeDuration = 0.6;
    private readonly List<Stroke> strokes = new();
    private readonly SKPaint paint = new()
    {
        IsAntialias = true,
        Style = SKPaintStyle.Stroke,
        StrokeCap = SKStrokeCap.Round,
        StrokeJoin = SKStrokeJoin.Round,
    };
    private Stroke? current;

    public bool IsDrawing => current != null;
    public SKColor Color { get; set; } = new(0x87, 0x54, 0xF2);

    /// <summary>True while a finished stroke is about to fade or fading.</summary>
    public bool Fading { get; private set; }

    public void Begin(Vector2 point, float width)
    {
        current = new Stroke { Color = Color, Width = width };
        current.Points.Add(point);
        strokes.Add(current);
    }

    public void Extend(Vector2 point, float minStep)
    {
        if (current == null || Vector2.Distance(point, current.Points[^1]) < minStep)
        {
            return;
        }
        current.Points.Add(point);
        current.Dirty = true;
    }

    public void End(double now)
    {
        if (current == null)
        {
            return;
        }
        current.EndedAt = now;
        current = null;
    }

    public void Clear(Damage? damage)
    {
        foreach (var s in strokes)
        {
            damage?.Add(s.Bounds);
            s.Path?.Dispose();
        }
        strokes.Clear();
        current = null;
        Fading = false;
    }

    /// <summary>Move fades along, rebuild changed strokes, and report what has to be repainted.</summary>
    public void Update(double now, float scale, Damage damage)
    {
        bool keep = Preferences.FadeSeconds <= 0;
        double delay = Math.Max(0.5, Preferences.FadeSeconds);
        Fading = false;
        for (int i = strokes.Count - 1; i >= 0; i--)
        {
            var s = strokes[i];
            float opacity = 1;
            if (!keep && s.EndedAt is { } end && now > end + delay)
            {
                double t = (now - end - delay) / FadeDuration;
                if (t >= 1)
                {
                    damage.Add(s.Bounds);
                    s.Path?.Dispose();
                    strokes.RemoveAt(i);
                    continue;
                }
                Fading = true;
                opacity = (float)(1 - t * t); // ease in
            }
            if (opacity != s.Opacity)
            {
                s.Opacity = opacity;
                damage.Add(s.Bounds);
            }
            if (s.Dirty)
            {
                Rebuild(s, scale);
                // Only the end of the line changed: the last points and the curve leading into them.
                var tail = Around(s.Points.Skip(Math.Max(0, s.Points.Count - 4)), s, scale);
                damage.Add(tail);
                s.Dirty = false;
            }
        }
    }

    public void Draw(SKCanvas canvas, SKRect clip, float scale)
    {
        foreach (var s in strokes)
        {
            if (s.Path == null || !s.Bounds.IntersectsWith(clip))
            {
                continue;
            }
            paint.StrokeWidth = s.Width;
            canvas.Save();
            canvas.Translate(1 * scale, 1.5f * scale);
            paint.Color = SKColors.Black.WithAlpha((byte)(0.18f * s.Opacity * 255));
            canvas.DrawPath(s.Path, paint);
            canvas.Restore();
            paint.Color = s.Color.WithAlpha((byte)(s.Opacity * 255));
            canvas.DrawPath(s.Path, paint);
        }
    }

    private static SKRect Around(IEnumerable<Vector2> points, Stroke s, float scale)
    {
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        foreach (var p in points)
        {
            l = Math.Min(l, p.X);
            t = Math.Min(t, p.Y);
            r = Math.Max(r, p.X);
            b = Math.Max(b, p.Y);
        }
        float pad = s.Width / 2 + 2 * scale + 2;
        return new SKRect(l - pad, t - pad, r + pad, b + pad);
    }

    /// <summary>Same smoothing as the macOS version: quadratic curves through the midpoints.</summary>
    private static void Rebuild(Stroke s, float scale)
    {
        s.Path?.Dispose();
        var path = new SKPath();
        var pts = s.Points;
        path.MoveTo(pts[0].X, pts[0].Y);
        if (pts.Count == 1)
        {
            path.LineTo(pts[0].X, pts[0].Y);
        }
        for (int i = 1; i < pts.Count; i++)
        {
            var prev = pts[i - 1];
            var mid = (prev + pts[i]) / 2;
            path.QuadTo(prev.X, prev.Y, mid.X, mid.Y);
        }
        if (pts.Count > 1)
        {
            path.LineTo(pts[^1].X, pts[^1].Y);
        }
        s.Path = path;
        s.Bounds = Around(pts, s, scale);
    }
}
