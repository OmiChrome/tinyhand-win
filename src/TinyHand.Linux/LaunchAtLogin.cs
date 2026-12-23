namespace TinyHand;

/// <summary>Where TinyHand is started from: the AppImage file itself, not its temporary mount.</summary>
internal static class Launcher
{
    public static string? AppImage => Environment.GetEnvironmentVariable("APPIMAGE") is { Length: > 0 } path && File.Exists(path) ? path : null;

    public static string Path => AppImage ?? Environment.ProcessPath ?? "tinyhand";

    /// <summary>Quoted for an Exec= line in a .desktop file.</summary>
    public static string Exec => "\"" + Path.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("`", "\\`").Replace("$", "\\$").Replace("%", "%%") + "\"";

    public static string ConfigHome =>
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    public static string DataHome =>
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify);

    /// <summary>Write only when something changed, so nothing watching the folder wakes up for no reason.</summary>
    public static void WriteIfChanged(string path, string text)
    {
        if (!File.Exists(path) || File.ReadAllText(path) != text)
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
            File.WriteAllText(path, text);
        }
    }
}

/// <summary>"Open at login" through the standard autostart folder.</summary>
internal static class LaunchAtLogin
{
    private static string FilePath => System.IO.Path.Combine(Launcher.ConfigHome, "autostart", "tinyhand.desktop");

    private static string Entry => $"""
        [Desktop Entry]
        Type=Application
        Name=TinyHand
        Comment=A tiny hand for your PC
        Exec={Launcher.Exec} --background
        Icon=tinyhand
        Terminal=false
        X-GNOME-Autostart-enabled=true

        """;

    public static bool Enabled
    {
        get => File.Exists(FilePath);
        set
        {
            try
            {
                if (value)
                {
                    Launcher.WriteIfChanged(FilePath, Entry);
                }
                else
                {
                    File.Delete(FilePath);
                }
            }
            catch (Exception e)
            {
                Log.Write($"launch at login change failed: {e.Message}");
            }
            Preferences.NotifyChanged();
        }
    }

    /// <summary>
    /// Window managers such as Sway, Hyprland and i3 don't read the autostart folder unless something
    /// like dex or systemd's xdg-autostart does it for them.
    /// </summary>
    public static bool NeedsHelp =>
        (Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").ToLowerInvariant() is var d
        && new[] { "sway", "hyprland", "i3", "river", "bspwm", "awesome", "niri", "dwl", "openbox" }.Any(d.Contains);

    /// <summary>Keep the entry pointing at this copy if the AppImage was moved. Dev builds never take it over.</summary>
    public static void RefreshPath()
    {
        try
        {
            if (Enabled && Launcher.AppImage != null)
            {
                Launcher.WriteIfChanged(FilePath, Entry);
            }
        }
        catch (Exception e)
        {
            Log.Write($"autostart refresh failed: {e.Message}");
        }
    }
}

/// <summary>Puts the AppImage in the app launcher. The Arch package brings its own entry.</summary>
internal static class DesktopEntry
{
    public static void Install()
    {
        if (Launcher.AppImage is not { } image)
        {
            return;
        }
        try
        {
            var icon = System.IO.Path.Combine(Launcher.DataHome, "icons", "hicolor", "256x256", "apps", "tinyhand.png");
            if (!File.Exists(icon) && Paths.Asset("AppIcon.png") is { } source)
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(icon)!);
                using var full = SkiaSharp.SKImage.FromEncodedData(source);
                using var small = Overlay.HandPainter.Downscale(full, 256, 256);
                using var png = small.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100);
                File.WriteAllBytes(icon, png.ToArray());
            }
            Launcher.WriteIfChanged(System.IO.Path.Combine(Launcher.DataHome, "applications", "tinyhand.desktop"), $"""
                [Desktop Entry]
                Type=Application
                Name=TinyHand
                GenericName=Presentation pointer
                Comment=A tiny hand for your PC
                Exec={Launcher.Exec}
                TryExec={image}
                Icon=tinyhand
                Terminal=false
                Categories=Utility;
                Keywords=pointer;presentation;laser;draw;annotate;
                StartupWMClass=tinyhand
                Actions=toggle;settings;

                [Desktop Action toggle]
                Name=Turn the pointer on or off
                Exec={Launcher.Exec} toggle

                [Desktop Action settings]
                Name=Settings
                Exec={Launcher.Exec} settings

                """);
        }
        catch (Exception e)
        {
            Log.Write($"app launcher entry failed: {e.Message}");
        }
    }
}
