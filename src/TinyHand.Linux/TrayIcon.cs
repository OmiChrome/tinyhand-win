using Avalonia.Controls;
using Avalonia.Media.Imaging;
using SkiaSharp;

namespace TinyHand;

/// <summary>
/// The tray icon and its menu, through the StatusNotifierItem standard that KDE, waybar, swaybar and
/// most panels show (GNOME needs the AppIndicator extension). Everything in it also works from the
/// command line and by launching TinyHand again, for desktops without a tray.
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    public event Action? Toggle, Clear, Sound, Settings, CheckForUpdates, Quit;

    private readonly Avalonia.Controls.TrayIcon icon = new();
    private readonly NativeMenuItem toggle = new("Turn Pointer On");
    private readonly NativeMenuItem clear = new("Clear Drawing");
    private readonly NativeMenuItem sound = new("Tap Sound") { ToggleType = MenuItemToggleType.CheckBox };
    private readonly WindowIcon? idleIcon = Load("tray_off@3x");
    private readonly WindowIcon? activeIcon = Load("tray_on@3x");

    public TrayIcon()
    {
        var settings = new NativeMenuItem("Settings…");
        var updates = new NativeMenuItem("Check for Updates…") { IsVisible = Updater.IsAvailable };
        var quit = new NativeMenuItem("Quit TinyHand");
        toggle.Click += (_, _) => Toggle?.Invoke();
        clear.Click += (_, _) => Clear?.Invoke();
        sound.Click += (_, _) => Sound?.Invoke();
        settings.Click += (_, _) => Settings?.Invoke();
        updates.Click += (_, _) => CheckForUpdates?.Invoke();
        quit.Click += (_, _) => Quit?.Invoke();
        icon.Menu = new NativeMenu { toggle, clear, sound, new NativeMenuItemSeparator(), settings, updates, new NativeMenuItemSeparator(), quit };
        icon.Clicked += (_, _) => Toggle?.Invoke();
        icon.Icon = idleIcon;
        icon.IsVisible = true;
    }

    public void Update(bool active, bool soundOn)
    {
        icon.Icon = active ? activeIcon : idleIcon;
        icon.ToolTipText = active ? "TinyHand is on" : "TinyHand";
        toggle.Header = $"{(active ? "Turn Pointer Off" : "Turn Pointer On")}  ({Preferences.ToggleShortcut.Display})";
        clear.Header = $"Clear Drawing  ({Preferences.ClearShortcut.Display})";
        sound.IsChecked = soundOn;
    }

    /// <summary>The glyph files are black; panels on Linux are nearly always dark, so draw them light.</summary>
    private static WindowIcon? Load(string name)
    {
        if (Paths.Asset($"{name}.png") is not { } path)
        {
            return null;
        }
        using var source = SKBitmap.Decode(path);
        const int size = 48;
        using var surface = SKSurface.Create(new SKImageInfo(size, size, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var filter = SKColorFilter.CreateBlendMode(new SKColor(0xF2, 0xEA, 0xD8), SKBlendMode.SrcIn);
        using var paint = new SKPaint { ColorFilter = filter };
        using var image = SKImage.FromBitmap(source);
        float scale = Math.Min((float)size / image.Width, (float)size / image.Height);
        float w = image.Width * scale, h = image.Height * scale;
        surface.Canvas.DrawImage(image, SKRect.Create((size - w) / 2, (size - h) / 2, w, h),
            new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear), paint);
        using var result = surface.Snapshot();
        return new WindowIcon(HandAsset.ToBitmap(result));
    }

    public void Dispose() => icon.Dispose();
}
