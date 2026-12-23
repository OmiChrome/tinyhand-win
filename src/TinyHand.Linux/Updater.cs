using Avalonia.Threading;
using Velopack;
using Velopack.Sources;

namespace TinyHand;

/// <summary>Self-updates: the AppImage with Velopack like on Windows, the Arch package and the tar.gz with <see cref="PackageUpdate"/>.</summary>
internal static class Updater
{
    public const string RepoUrl = "https://github.com/OmiChrome/tinyhand-win";

    /// <summary>
    /// Update feed (releases.linux.json + packages), published to GitHub Pages by the release workflow
    /// so the GitHub releases themselves only carry the downloads.
    /// </summary>
    public const string DefaultFeedUrl = "https://omichrome.github.io/tinyhand-win/updates";

    /// <summary>TH_UPDATE_FEED overrides the feed (for testing updates against a local folder).</summary>
    public static string FeedUrl =>
        Environment.GetEnvironmentVariable("TH_UPDATE_FEED") is { Length: > 0 } custom ? custom : DefaultFeedUrl;

    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(6);

    private static UpdateManager? manager;
    private static DispatcherTimer? timer;
    private static UpdateInfo? ready;
    private static PackageUpdate? readyPackage;
    private static bool installing;
    private static string? downloading;
    private static int percent;
    private static bool busy;
    private static UI.UpdateWindow? window;

    /// <summary>Lets Velopack finish an update that was just put in place.</summary>
    public static void HandleUpdateHooks()
    {
        if (Launcher.AppImage == null)
        {
            return;
        }
        try
        {
            VelopackApp.Build().Run();
        }
        catch (Exception e)
        {
            Log.Write($"velopack hooks failed: {e.Message}");
        }
    }

    private static UpdateManager? Manager
    {
        get
        {
            if (manager == null && Launcher.AppImage != null)
            {
                try
                {
                    manager = new UpdateManager(new SimpleWebSource(FeedUrl));
                }
                catch (Exception e)
                {
                    Log.Write($"update manager unavailable: {e.Message}");
                }
            }
            return manager;
        }
    }

    /// <summary>True for every download; false for a dev build, or a tar.gz unpacked where only root can write.</summary>
    public static bool IsAvailable => Manager?.IsInstalled == true || PackageUpdate.Kind != null;

    public static void Start()
    {
        if (!IsAvailable)
        {
            return;
        }
        timer = new DispatcherTimer { Interval = CheckEvery };
        timer.Tick += (_, _) =>
        {
            if (Preferences.AutoUpdate)
            {
                CheckNow(interactive: false);
            }
        };
        timer.Start();
        if (Preferences.AutoUpdate)
        {
            // Give the app a moment to settle after launch.
            var first = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
            first.Tick += (_, _) =>
            {
                first.Stop();
                CheckNow(interactive: false);
            };
            first.Start();
        }
    }

    private static UI.UpdateWindow Window
    {
        get
        {
            if (window == null)
            {
                window = new UI.UpdateWindow();
                window.RestartClicked += Restart;
            }
            return window;
        }
    }

    /// <summary>
    /// Look for an update. Interactive checks (from the menu or Settings) show progress straight away;
    /// automatic ones stay silent until an update is downloaded and ready.
    /// </summary>
    public static async void CheckNow(bool interactive)
    {
        if (!IsAvailable || installing)
        {
            return;
        }
        if (ready != null || readyPackage != null)
        {
            ShowReady();
            return;
        }
        if (busy)
        {
            // Already checking or downloading (maybe automatically): show where it's at.
            if (interactive)
            {
                if (downloading != null)
                {
                    Window.ShowDownloading(downloading, percent);
                }
                else
                {
                    Window.ShowChecking();
                }
                Window.ShowOnTop();
            }
            return;
        }
        busy = true;
        if (interactive)
        {
            Window.ShowChecking();
            Window.ShowOnTop();
        }
        try
        {
            var package = PackageUpdate.Kind != null ? await PackageUpdate.Find(FeedUrl) : null;
            var info = PackageUpdate.Kind == null ? await Manager!.CheckForUpdatesAsync() : null;
            if (info == null && package == null)
            {
                Log.Write("update check: up to date");
                if (interactive)
                {
                    Window.ShowMessage("You're up to date", $"TinyHand {AppController.Version} is the latest version.");
                    Window.ShowOnTop();
                }
                return;
            }
            var version = package?.Version ?? info!.TargetFullRelease.Version.ToString();
            Log.Write($"update {version} found; downloading {(info?.DeltasToTarget is { Length: > 0 } deltas ? $"{deltas.Length} delta(s)" : "full package")}");
            downloading = version;
            percent = 0;
            if (interactive)
            {
                Window.ShowDownloading(version, 0);
            }
            var dispatcher = Dispatcher.UIThread;
            void Progress(int p) => dispatcher.Post(() =>
            {
                percent = p;
                if (downloading != null && Window.IsVisible)
                {
                    Window.ShowDownloading(version, p);
                }
            });
            await (package?.Download(Progress) ?? Manager!.DownloadUpdatesAsync(info!, Progress));
            Log.Write($"update {version} downloaded");
            ready = info;
            readyPackage = package;
            downloading = null;
            ShowReady();
        }
        catch (Exception e)
        {
            Log.Write($"update failed: {e}");
            downloading = null;
            if (interactive || Window.IsVisible)
            {
                Window.ShowMessage("Couldn't update", "TinyHand couldn't download the update. Check your connection and try again.");
                Window.ShowOnTop();
            }
        }
        finally
        {
            busy = false;
        }
    }

    private static void ShowReady()
    {
        Window.ShowReady(readyPackage?.Version ?? ready!.TargetFullRelease.Version.ToString(), asksPassword: PackageUpdate.Kind == PackageUpdate.Pacman);
        Window.ShowOnTop();
    }

    private static async void Restart()
    {
        if (readyPackage is { } package)
        {
            await InstallPackage(package);
            return;
        }
        if (ready == null || Manager == null)
        {
            return;
        }
        Log.Write($"restarting into {ready.TargetFullRelease.Version}");
        Manager.ApplyUpdatesAndRestart(ready);
    }

    private static async Task InstallPackage(PackageUpdate package)
    {
        if (installing)
        {
            return;
        }
        installing = true;
        Window.ShowInstalling(package.Version);
        try
        {
            var outcome = await package.Install();
            if (outcome == PackageUpdate.Outcome.Installed)
            {
                readyPackage = null;
                PackageUpdate.StartAfterExit();
                App.Quit();
            }
            else if (outcome == PackageUpdate.Outcome.Cancelled)
            {
                ShowReady();
            }
            else
            {
                Window.ShowMessage($"TinyHand {package.Version} is downloaded", "This desktop couldn't install it. Run this in a terminal, then restart TinyHand:", package.Command);
            }
        }
        catch (Exception e)
        {
            Log.Write($"install failed: {e}");
            readyPackage = null;
            Window.ShowMessage("Couldn't update", "TinyHand couldn't install the update. Your current version still works; check for updates to try again.");
        }
        finally
        {
            installing = false;
        }
    }

    /// <summary>When quitting with a downloaded update that wasn't applied, install it quietly.</summary>
    public static void ApplyOnExit()
    {
        // pacman would ask for the password while the session may be ending, so that one waits for a click.
        if (readyPackage != null && !installing && PackageUpdate.Kind == PackageUpdate.Tar)
        {
            try
            {
                Task.Run(readyPackage.Install).Wait();
            }
            catch (Exception e)
            {
                Log.Write($"install on exit failed: {e.InnerException?.Message}");
            }
        }
        if (ready == null || Manager == null)
        {
            return;
        }
        try
        {
            Manager.WaitExitThenApplyUpdates(ready, silent: true, restart: false);
        }
        catch (Exception e)
        {
            Log.Write($"apply on exit failed: {e.Message}");
        }
    }
}
