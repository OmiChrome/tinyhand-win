using Avalonia;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace TinyHand.UI;

/// <summary>TinyHand's own look, the same as on Windows: always dark, warm tones, lavender accent.</summary>
internal static class Theme
{
    public static readonly Color Background = Color.FromRgb(0x1A, 0x12, 0x18);
    public static readonly Color Card = Color.FromRgb(0x26, 0x1C, 0x24);
    public static readonly Color CardStroke = Color.FromRgb(0x36, 0x2A, 0x33);
    public static readonly Color Popup = Color.FromRgb(0x22, 0x18, 0x20);
    public static readonly Color Text = Color.FromRgb(0xF2, 0xEA, 0xD8);
    public static readonly Color Accent = Color.FromRgb(0x87, 0x54, 0xF2);   // the lavender hand's ink
    public static readonly Color AccentLight = Color.FromRgb(0x9E, 0x74, 0xF6);
    public static readonly Color AccentLighter = Color.FromRgb(0xB8, 0x9A, 0xF8);
    public static readonly Color AccentDark = Color.FromRgb(0x6F, 0x3F, 0xDB);

    public static Color A(Color c, double alpha) => Color.FromArgb((byte)(alpha * 255), c.R, c.G, c.B);

    public static void Apply(Application app)
    {
        app.RequestedThemeVariant = ThemeVariant.Dark;
        var fluent = new FluentTheme();
        fluent.Palettes[ThemeVariant.Dark] = new ColorPaletteResources
        {
            Accent = Accent,
            RegionColor = Background,
            BaseHigh = Text,
        };
        app.Styles.Add(fluent);

        var r = app.Resources;
        void Brush(string key, Color c) => r[key] = new SolidColorBrush(c);

        Brush("AccentButtonBackground", Accent);
        Brush("AccentButtonBackgroundPointerOver", AccentLight);
        Brush("AccentButtonBackgroundPressed", AccentDark);
        Brush("AccentButtonForeground", Colors.White);
        Brush("ButtonBackground", A(Text, 0.08));
        Brush("ButtonBackgroundPointerOver", A(Text, 0.13));
        Brush("ButtonBackgroundPressed", A(Text, 0.05));
        Brush("ComboBoxBackground", A(Text, 0.06));
        Brush("ComboBoxBackgroundPointerOver", A(Text, 0.10));
        Brush("ComboBoxBackgroundPressed", A(Text, 0.04));
        Brush("ComboBoxBorderBrush", A(Text, 0.12));
        Brush("ComboBoxBorderBrushPointerOver", A(Text, 0.2));
        Brush("ComboBoxDropDownBackground", Popup);
        Brush("ComboBoxDropDownBorderBrush", CardStroke);
        Brush("FlyoutPresenterBackground", Popup);
        Brush("FlyoutBorderThemeBrush", CardStroke);
        Brush("TextControlBackground", A(Text, 0.06));
        Brush("TextControlBackgroundPointerOver", A(Text, 0.08));
        Brush("TextControlBackgroundFocused", A(Text, 0.04));
        Brush("TextControlBorderBrush", A(Text, 0.14));
        Brush("TextControlBorderBrushPointerOver", A(Text, 0.2));
        r["ControlCornerRadius"] = new CornerRadius(6);
        r["OverlayCornerRadius"] = new CornerRadius(8);
    }
}
