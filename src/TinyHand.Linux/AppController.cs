using Avalonia.Threading;
using TinyHand.Input;

namespace TinyHand;

/// <summary>The app: tray icon, menu, global shortcuts and the windows. UI thread only.</summary>
internal sealed class AppController : IDisposable
{
    private readonly TrayIcon tray = new();
    private readonly OverlayController overlay;
    private readonly ShortcutManager shortcuts;
    private UI.SettingsWindow? settings;
    private UI.WelcomeWindow? welcome;

    public AppController()
    {
        overlay = new OverlayController();
        shortcuts = new ShortcutManager(overlay);
    }

    public static string Version =>
        typeof(AppController).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "dev";

    /// <summary>How global shortcuts work on this desktop, for the settings window.</summary>
    public static ShortcutManager? Shortcuts { get; private set; }

    public void Start(string command)
    {
        Shortcuts = shortcuts;
        HandAsset.PreloadThumbnails(PointerStyle.All.Select(s => s.AssetName).OfType<string>());
        Log.Write($"launch {Environment.ProcessPath} v{Version} ({Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP")})");

        overlay.ActiveChanged += () =>
        {
            shortcuts.SetActive(overlay.IsActive);
            UpdateTray();
        };
        overlay.SoundChanged += UpdateTray;
        overlay.ConnectionLost += App.Quit;
        Preferences.Changed += UpdateTray;
        tray.Toggle += overlay.Toggle;
        tray.Clear += overlay.ClearInk;
        tray.Sound += () => overlay.SoundOn = !overlay.SoundOn;
        tray.Settings += () => OpenSettings(null);
        tray.CheckForUpdates += CheckForUpdates;
        tray.Quit += Quit;
        UpdateTray();

        DesktopEntry.Install();
        LaunchAtLogin.RefreshPath();
        shortcuts.Start();
        Updater.Start();

        // Once the event loop runs.
        Dispatcher.UIThread.Post(() =>
        {
            if (!overlay.Available)
            {
                OpenSettings(null);
            }
            else if (command is "toggle" or "on")
            {
                overlay.Activate();
            }
            else if (command.StartsWith("settings") || command == "update")
            {
                Command(command);
            }
            else if (!Preferences.WelcomeShown && command != "background")
            {
                ShowWelcome();
            }
        });
    }

    /// <summary>A command from another "tinyhand ..." launch. Called on a background thread.</summary>
    public string Command(string line)
    {
        var words = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        switch (words.FirstOrDefault())
        {
            case "interact-down":
                overlay.Engine.Post(() => overlay.Engine.SetInteracting(true));
                break;
            case "interact-up":
                overlay.Engine.Post(() => overlay.Engine.SetInteracting(false));
                break;
            case "toggle":
                Dispatcher.UIThread.Post(overlay.Toggle);
                break;
            case "on":
                Dispatcher.UIThread.Post(overlay.Activate);
                break;
            case "off":
                Dispatcher.UIThread.Post(overlay.Exit);
                break;
            case "clear":
                overlay.ClearInk();
                break;
            case "settings":
                UI.SettingsSection? page = words.Length > 1 && Enum.TryParse<UI.SettingsSection>(words[1], true, out var section) ? section : null;
                Dispatcher.UIThread.Post(() => OpenSettings(page));
                break;
            case "update":
                Dispatcher.UIThread.Post(CheckForUpdates);
                break;
            case "status":
                return $"{(overlay.IsActive ? "on" : "off")} overlay={overlay.Engine.BackendName} shortcuts={shortcuts.Name}";
            case "quit":
                Dispatcher.UIThread.Post(Quit);
                break;
        }
        return "";
    }

    private void CheckForUpdates()
    {
        overlay.Exit();
        if (Updater.IsAvailable)
        {
            Updater.CheckNow(interactive: true);
        }
        else
        {
            OpenSettings(UI.SettingsSection.About);
        }
    }

    private void UpdateTray() => tray.Update(overlay.IsActive, overlay.SoundOn);

    private void OpenSettings(UI.SettingsSection? page)
    {
        overlay.Exit();
        settings ??= new UI.SettingsWindow(overlay)
        {
            ApplyToggleShortcut = s => shortcuts.Apply(s, isToggle: true),
            ApplyClearShortcut = s => shortcuts.Apply(s, isToggle: false),
        };
        settings.RecordingChanged -= OnRecording;
        settings.RecordingChanged += OnRecording;
        settings.ShowAndActivate(page);
    }

    private void OnRecording(bool recording) => shortcuts.Pause(recording);

    private void ShowWelcome()
    {
        welcome = new UI.WelcomeWindow();
        welcome.TryIt += overlay.Activate;
        welcome.ShowAndActivate();
    }

    private void Quit()
    {
        overlay.Deactivate();
        App.Quit();
    }

    public void Dispose()
    {
        shortcuts.Dispose();
        overlay.Dispose();
        tray.Dispose();
    }
}
