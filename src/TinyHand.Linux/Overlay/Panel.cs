using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>A floating dark card (toolbar, ink colours, hint, tooltip) kept as one image and faded as a whole.</summary>
internal sealed class Panel(float radius)
{
    public const float ShadowMargin = 14;

    private SKImage? image;
    private float opacity;
    private float target;
    private float speed;

    /// <summary>The visible card in overlay pixels, without the shadow around it.</summary>
    public SKRectI Card { get; private set; }

    private SKRectI Outer { get; set; }
    public bool IsVisible => opacity > 0 || target > 0;
    public bool Animating => opacity != target;

    /// <summary>Redraw the card. <paramref name="content"/> draws in unscaled units from the card's corner.</summary>
    public void Render(SKRectI card, float scale, Damage damage, Action<SKCanvas> content)
    {
        damage.Add(Outer);
        int m = (int)Math.Round(ShadowMargin * scale);
        Card = card;
        Outer = new SKRectI(card.Left - m, card.Top - m, card.Right + m, card.Bottom + m);
        image?.Dispose();
        using var surface = SKSurface.Create(new SKImageInfo(Outer.Width, Outer.Height, SKColorType.Bgra8888, SKAlphaType.Premul));
        var canvas = surface.Canvas;
        canvas.Clear();
        canvas.Translate(m, m);
        canvas.Scale(scale);
        float w = card.Width / scale, h = card.Height / scale;
        var rect = new SKRoundRect(new SKRect(0, 0, w, h), radius);
        using var p = new SKPaint { IsAntialias = true };
        using (var blur = SKMaskFilter.CreateBlur(SKBlurStyle.Normal, 4.5f))
        {
            p.MaskFilter = blur;
            p.Color = new SKColor(0, 0, 0, 0x59);
            canvas.Save();
            canvas.ClipRoundRect(rect, SKClipOperation.Difference, true);
            canvas.Translate(0, 3);
            canvas.DrawRoundRect(rect, p);
            canvas.Restore();
            p.MaskFilter = null;
        }
        p.Color = new SKColor(0x1E, 0x1E, 0x22, 0xEE);
        canvas.DrawRoundRect(rect, p);
        p.Color = new SKColor(255, 255, 255, 0x2A);
        p.Style = SKPaintStyle.Stroke;
        p.StrokeWidth = 1;
        canvas.DrawRoundRect(new SKRoundRect(new SKRect(0.5f, 0.5f, w - 0.5f, h - 0.5f), radius - 0.5f), p);
        content(canvas);
        image = surface.Snapshot();
        damage.Add(Outer);
    }

    public void FadeTo(float value, double seconds)
    {
        target = value;
        speed = (float)(1 / Math.Max(0.001, seconds));
    }

    public void HideNow()
    {
        opacity = target = 0;
    }

    public void Update(double dt, Damage damage)
    {
        if (opacity == target)
        {
            return;
        }
        float step = speed * (float)dt;
        opacity = opacity < target ? Math.Min(target, opacity + step) : Math.Max(target, opacity - step);
        damage.Add(Outer);
    }

    public void Draw(SKCanvas canvas, SKRect clip)
    {
        if (image == null || opacity <= 0 || !SKRect.Create(Outer.Left, Outer.Top, Outer.Width, Outer.Height).IntersectsWith(clip))
        {
            return;
        }
        using var p = new SKPaint { Color = SKColors.White.WithAlpha((byte)(opacity * 255)) };
        canvas.DrawImage(image, Outer.Left, Outer.Top, p);
    }
}
