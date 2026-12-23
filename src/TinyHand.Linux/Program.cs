using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Threading;

namespace TinyHand;

internal static class Program
{
    private const string Usage = """
        TinyHand: a tiny hand for your PC.

        tinyhand                  start (or open the settings if it is already running)
        tinyhand toggle           turn the pointer on or off; bind a key to this
        tinyhand on | off         turn it on, or put it away
        tinyhand clear            clear the drawing
        tinyhand settings [page]  general, pointers, appearance, drawing, sound or about
        tinyhand update           look for a new version
        tinyhand quit             close TinyHand

        --background              start without opening anything
        --version, --help
        """;

    private static readonly string[] Commands = { "toggle", "on", "off", "clear", "settings", "interact-down", "interact-up", "update", "quit", "status" };

    [STAThread]
    private static int Main(string[] args)
    {
        var command = args.Length > 0 ? args[0].TrimStart('-').ToLowerInvariant() : "";
        if (command is "help" or "h")
        {
            Console.WriteLine(Usage);
            return 0;
        }
        if (command == "version")
        {
            Console.WriteLine(AppController.Version);
            return 0;
        }
        bool known = Commands.Contains(command);
        var message = known ? string.Join(' ', args).TrimStart('-') : command == "background" ? "background" : "settings";

        // Already running: hand the command to that copy. This path stays free of any UI setup, so
        // compositor shortcuts that run "tinyhand toggle" react at once.
        if (Ipc.Send(message) is { } answer)
        {
            if (answer.Length > 0)
            {
                Console.WriteLine(answer);
            }
            return 0;
        }
        if (command is "off" or "clear" or "interact-down" or "interact-up" or "quit" or "status")
        {
            Console.Error.WriteLine("TinyHand isn't running.");
            return 1;
        }

        Updater.HandleUpdateHooks();
        using var ipc = Ipc.Listen();
        if (ipc == null)
        {
            // Lost a race with another copy that is just starting.
            Thread.Sleep(500);
            return Ipc.Send(message) == null ? 1 : 0;
        }
        if (!Has("DISPLAY") && !Has("WAYLAND_DISPLAY"))
        {
            Console.Error.WriteLine("TinyHand needs a graphical session (neither WAYLAND_DISPLAY nor DISPLAY is set).");
            return 1;
        }
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"crash: {e.ExceptionObject}");
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Log.Write($"background error: {e.Exception.InnerException?.Message}");
            e.SetObserved();
        };

        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .With(new FontManagerOptions { DefaultFamilyName = "fonts:Inter#Inter" })
            .With(new X11PlatformOptions { WmClass = "tinyhand" });
        if (!Has("DISPLAY"))
        {
            // The settings window normally goes through X11 or Xwayland, which every desktop has had for
            // decades. Pure Wayland sessions use Avalonia's newer native support.
            builder = builder.UseWayland().With(new WaylandPlatformOptions { AppId = "tinyhand" });
        }
        App.StartCommand = known ? message : command == "background" ? "background" : "";
        App.Ipc = ipc;
        try
        {
            return builder.StartWithClassicDesktopLifetime(Array.Empty<string>(), ShutdownMode.OnExplicitShutdown);
        }
        catch (Exception e)
        {
            Log.Write($"could not start: {e}");
            Console.Error.WriteLine($"TinyHand could not start: {e.Message}");
            return 1;
        }
    }

    public static bool Has(string variable) => !string.IsNullOrEmpty(Environment.GetEnvironmentVariable(variable));
}

internal sealed class App : Application
{
    public static string StartCommand = "";
    public static Ipc? Ipc;

    /// <summary>Windows normally hide when closed; once this is set they really close.</summary>
    public static bool Quitting { get; private set; }

    private AppController? controller;

    public override void Initialize() => UI.Theme.Apply(this);

    public override void OnFrameworkInitializationCompleted()
    {
        Dispatcher.UIThread.UnhandledException += (_, e) =>
        {
            Log.Write($"UI error: {e.Exception}");
            e.Handled = true;
        };
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime life)
        {
            return;
        }
        life.Exit += (_, _) =>
        {
            controller?.Dispose();
            // A downloaded update the user said "Later" to installs quietly now.
            Updater.ApplyOnExit();
        };
        controller = new AppController();
        controller.Start(StartCommand);
        Ipc!.Received = controller.Command;
        base.OnFrameworkInitializationCompleted();
    }

    public static void Quit()
    {
        Quitting = true;
        (Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.Shutdown();
    }
}
