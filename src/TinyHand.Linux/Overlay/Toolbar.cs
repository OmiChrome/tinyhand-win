using System.Numerics;
using SkiaSharp;
using TinyHand.UI;

namespace TinyHand.Overlay;

/// <summary>
/// The strip at the bottom of the screen while the pointer is on: pinned pointers, ink colour, tap
/// sound and exit, plus the first-run hint and the ink colour tray. Windows uses little WPF windows;
/// here it is drawn straight into the overlay, because an ordinary window can't float above
/// everything on Wayland. Same sizes, colours and timings. Overlay thread only.
/// </summary>
internal sealed class Toolbar
{
    public Action<PointerStyle>? Picked;
    public Action? SoundToggled;
    public Action? ExitClicked;
    public Action<InkChoice>? InkPicked;

    private sealed record Button(SKRect Rect, float Radius, string Tip, bool Selected, Action<SKCanvas, SKPoint> Icon, Action Click);

    private readonly Panel panel = new(16);
    private readonly Panel tray = new(14);
    private readonly Panel hint = new(12);
    private readonly Panel tip = new(7);
    private readonly List<Button> buttons = new();
    private readonly List<Button> swatches = new();

    private int width, height, bottom;
    private float scale = 1;
    private PointerStyle current = PointerStyle.Lavender;
    private bool soundOn = true;
    private bool inkOpen;
    private bool stale = true;
    private (string Key, string Text)[]? hintParts;
    private double hintUntil;
    private string? hovered;
    private string? pressed;
    private double hoverSince;
    private string? tipShown;

    public bool Revealed { get; private set; }

    public bool Animating => panel.Animating || tray.Animating || hint.Animating || tip.Animating
                             || (hovered != null && tipShown == null);

    public SKRectI Frame => inkOpen ? SKRectI.Union(panel.Card, tray.Card) : panel.Card;

    /// <summary><paramref name="workBottom"/> is the top edge of a panel at the bottom of the screen, or its height.</summary>
    public void PlaceOn(int screenWidth, int screenHeight, int workBottom, float screenScale)
    {
        if (width != screenWidth || height != screenHeight || bottom != workBottom || scale != screenScale)
        {
            (width, height, bottom, scale) = (screenWidth, screenHeight, workBottom, screenScale);
            inkOpen = false;
            stale = true;
        }
    }

    public void Select(PointerStyle style)
    {
        current = style;
        stale = true;
    }

    public void SetSoundOn(bool on)
    {
        soundOn = on;
        stale = true;
    }

    public void Invalidate() => stale = true;

    public void SetRevealed(bool value)
    {
        if (value == Revealed)
        {
            return;
        }
        Revealed = value;
        if (!value)
        {
            inkOpen = false;
            stale = true;
            hovered = pressed = null;
        }
        panel.FadeTo(value ? 1 : 0, value ? 0.15 : 0.35);
    }

    public void ShowHint(IEnumerable<(string, string)> parts, double until)
    {
        hintParts = parts.ToArray();
        hintUntil = until;
        stale = true;
        hint.FadeTo(1, 0.2);
    }

    public void HideHint()
    {
        if (hintParts != null)
        {
            hintParts = null;
            hint.FadeTo(0, 0.3);
        }
    }

    public void HideNow()
    {
        Revealed = false;
        inkOpen = false;
        hintParts = null;
        hovered = pressed = tipShown = null;
        panel.HideNow();
        tray.HideNow();
        hint.HideNow();
        tip.HideNow();
        stale = true;
    }

    public bool Contains(Vector2 p)
    {
        bool In(SKRectI r) => r.Contains((int)p.X, (int)p.Y);
        return Revealed && (In(panel.Card) || (inkOpen && In(tray.Card)));
    }

    // ---- Mouse -------------------------------------------------------------------------------

    private Button? At(Vector2 p)
    {
        Button? Hit(List<Button> list, SKRectI card) =>
            list.FirstOrDefault(b => b.Rect.Contains((p.X - card.Left) / scale, (p.Y - card.Top) / scale));
        return !Revealed ? null : (inkOpen ? Hit(swatches, tray.Card) : null) ?? Hit(buttons, panel.Card);
    }

    public void Hover(Vector2? p, double now)
    {
        var id = p is { } at ? At(at)?.Tip : null;
        if (id == hovered)
        {
            return;
        }
        hovered = id;
        hoverSince = now;
        if (id != pressed)
        {
            pressed = null;
        }
        stale = true;
    }

    public void Press(Vector2 p) => pressed = At(p)?.Tip;

    public void ReleaseAt(Vector2 p)
    {
        var button = At(p);
        if (button != null && button.Tip == pressed)
        {
            button.Click();
        }
        pressed = null;
    }

    // ---- Drawing -----------------------------------------------------------------------------

    private int Px(float v) => (int)Math.Round(v * scale);

    public void Update(double now, double dt, Damage damage)
    {
        if (hintParts != null && now > hintUntil)
        {
            HideHint();
        }
        if (stale && width > 0)
        {
            stale = false;
            Rebuild(damage);
        }
        bool showTip = hovered != null && now - hoverSince > 0.5;
        if (showTip && tipShown != hovered)
        {
            tipShown = hovered;
            RenderTip(damage);
            tip.FadeTo(1, 0.1);
        }
        else if (!showTip && tipShown != null)
        {
            tipShown = null;
            tip.FadeTo(0, 0.1);
        }
        tray.FadeTo(inkOpen ? 1 : 0, 0.12);
        panel.Update(dt, damage);
        tray.Update(dt, damage);
        hint.Update(dt, damage);
        tip.Update(dt, damage);
    }

    public void Draw(SKCanvas canvas, SKRect clip)
    {
        panel.Draw(canvas, clip);
        tray.Draw(canvas, clip);
        hint.Draw(canvas, clip);
        tip.Draw(canvas, clip);
    }

    private void Rebuild(Damage damage)
    {
        const float side = 40, gap = 3, padX = 11, padY = 9;
        var styles = Preferences.PinnedStyles.ToList();
        if (!styles.Contains(current))
        {
            styles.Add(current);
        }
        buttons.Clear();
        float x = padX;
        void Add(string label, bool selected, Action<SKCanvas, SKPoint> icon, Action click)
        {
            x += gap;
            buttons.Add(new Button(SKRect.Create(x, padY, side, side), 10, label, selected, icon, click));
            x += side + gap;
        }
        foreach (var style in styles)
        {
            Add(style.Title, style == current, (c, at) => Icons.DrawPointer(c, style, at, 40), () => Picked?.Invoke(style));
        }
        float separator = x + 6;
        x += 13;
        float inkCenter = 0;
        if (Preferences.ShowInkButton)
        {
            inkCenter = x + gap + side / 2;
            Add("Ink colour", inkOpen, (c, at) => Icons.DrawInkDot(c, Preferences.InkChoice.Resolved(current), at, 40), () =>
            {
                inkOpen = !inkOpen;
                stale = true;
            });
        }
        else
        {
            inkOpen = false;
        }
        var on = soundOn;
        Add(on ? "Tap sound on — click to mute" : "Tap sound off — click to unmute", false,
            (c, at) => Icons.Draw(c, on ? Icons.Volume : Icons.Mute, at, 19, SKColors.White.WithAlpha(on ? (byte)0xD9 : (byte)0x73)),
            () => SoundToggled?.Invoke());
        Add("Exit  (Esc)", false, (c, at) => Icons.Draw(c, Icons.Close, at, 18, SKColors.White.WithAlpha(0xD9)), () => ExitClicked?.Invoke());

        int w = Px(x + padX), h = Px(side + 2 * padY);
        int left = (width - w) / 2, top = bottom - Px(14) - h;
        panel.Render(new SKRectI(left, top, left + w, top + h), scale, damage, c =>
        {
            using var line = new SKPaint { Color = SKColors.White.WithAlpha(0x2E) };
            c.DrawRect(separator, padY + 8, 1, 24, line);
            DrawButtons(c, buttons);
        });

        // Ink colours, above the ink button.
        swatches.Clear();
        float sx = 7;
        foreach (var choice in Enum.GetValues<InkChoice>())
        {
            sx += gap;
            swatches.Add(new Button(SKRect.Create(sx, 6, 30, 30), 15, choice.Title(), choice == Preferences.InkChoice,
                (c, at) => Icons.DrawInkDot(c, choice.Color(), at, 30), () =>
                {
                    inkOpen = false;
                    stale = true;
                    InkPicked?.Invoke(choice);
                }));
            sx += 30 + gap;
        }
        int tw = Px(sx + 7), th = Px(42);
        int tx = Math.Clamp(left + Px(inkCenter) - tw / 2, 0, Math.Max(0, width - tw));
        int ty = top - Px(8) - th;
        tray.Render(new SKRectI(tx, ty, tx + tw, ty + th), scale, damage, c => DrawButtons(c, swatches));

        if (hintParts is { } parts)
        {
            const float size = 12.5f, between = 14;
            using var bold = new SKFont(Fonts.SemiBold, size);
            using var regular = new SKFont(Fonts.Regular, size);
            float Measure((string Key, string Text) p) => bold.MeasureText(p.Key) + regular.MeasureText(" " + p.Text);
            int hw = Px(parts.Sum(Measure) + between * (parts.Length - 1) + 34), hh = Px(36);
            int hx = (width - hw) / 2, hy = top - Px(12) - hh;
            hint.Render(new SKRectI(hx, hy, hx + hw, hy + hh), scale, damage, c =>
            {
                using var white = new SKPaint { IsAntialias = true, Color = SKColors.White };
                using var soft = new SKPaint { IsAntialias = true, Color = SKColors.White.WithAlpha(0xB3) };
                float at = 17;
                foreach (var p in parts)
                {
                    c.DrawText(p.Key, at, 22.5f, bold, white);
                    c.DrawText(" " + p.Text, at + bold.MeasureText(p.Key), 22.5f, regular, soft);
                    at += Measure(p) + between;
                }
            });
        }
    }

    private void DrawButtons(SKCanvas canvas, List<Button> list)
    {
        using var p = new SKPaint { IsAntialias = true };
        foreach (var b in list)
        {
            byte fill = b.Selected ? (byte)0x2E : b.Tip == hovered ? (byte)0x1A : (byte)0;
            if (fill > 0)
            {
                p.Color = SKColors.White.WithAlpha(fill);
                canvas.DrawRoundRect(b.Rect, b.Radius, b.Radius, p);
            }
            b.Icon(canvas, new SKPoint(b.Rect.MidX, b.Rect.MidY));
        }
    }

    private void RenderTip(Damage damage)
    {
        var card = swatches.Any(b => b.Tip == hovered) && inkOpen ? tray.Card : panel.Card;
        var button = (inkOpen ? swatches.FirstOrDefault(b => b.Tip == hovered) : null) ?? buttons.FirstOrDefault(b => b.Tip == hovered);
        if (button == null)
        {
            return;
        }
        using var font = new SKFont(Fonts.Regular, 12);
        var text = button.Tip;
        int w = Px(font.MeasureText(text) + 18), h = Px(26);
        int x = Math.Clamp(card.Left + Px(button.Rect.MidX) - w / 2, 0, Math.Max(0, width - w));
        int y = card.Top - Px(6) - h;
        tip.Render(new SKRectI(x, y, x + w, y + h), scale, damage, c =>
        {
            using var white = new SKPaint { IsAntialias = true, Color = SKColors.White };
            c.DrawText(text, 9, 17.2f, font, white);
        });
    }
}

/// <summary>Inter, the font the settings window uses too.</summary>
internal static class Fonts
{
    public static SKTypeface Regular { get; } = Load("Regular", SKFontStyle.Normal);
    public static SKTypeface SemiBold { get; } = Load("SemiBold", SKFontStyle.Bold);

    private static SKTypeface Load(string weight, SKFontStyle fallback)
    {
        try
        {
            using var stream = Avalonia.Platform.AssetLoader.Open(new Uri($"avares://Avalonia.Fonts.Inter/Assets/Inter-{weight}.ttf"));
            using var copy = new MemoryStream();
            stream.CopyTo(copy);
            return SKTypeface.FromData(SKData.CreateCopy(copy.ToArray()));
        }
        catch (Exception e)
        {
            Log.Write($"Inter {weight} unavailable: {e.Message}");
            return SKTypeface.FromFamilyName("sans-serif", fallback);
        }
    }
}
