using System.Collections.Concurrent;
using TinyHand.Overlay;

namespace TinyHand.Input;

/// <summary>
/// Picks the best source of global keys for this desktop and keeps it in step with the settings and
/// with the pointer going on and off. The work happens on its own thread, because some desktops
/// answer slowly.
/// </summary>
internal sealed class ShortcutManager : IDisposable
{
    private readonly OverlayController overlay;
    private readonly OverlayEngine engine;
    private readonly BlockingCollection<Action> work = new();
    private readonly Thread thread;
    private ShortcutSource? source;
    private Evdev? evdev;
    private bool active;

    public ShortcutManager(OverlayController overlay)
    {
        this.overlay = overlay;
        engine = overlay.Engine;
        thread = new Thread(() =>
        {
            foreach (var job in work.GetConsumingEnumerable())
            {
                try
                {
                    job();
                }
                catch (Exception e)
                {
                    Log.Write($"shortcuts: {e}");
                }
            }
        }) { IsBackground = true, Name = "TinyHand shortcuts" };
        thread.Start();
    }

    public string Name => (source?.Name ?? "none") + (evdev != null ? "+evdev" : "");

    /// <summary>This desktop gives apps no global shortcuts: the user has to bind "tinyhand toggle" themselves.</summary>
    public bool NeedsManualBinding => source == null && evdev == null;

    /// <summary>While the pointer is on, typing goes to TinyHand, not to the app underneath.</summary>
    public bool TakesKeyboard => !KeyboardFree;

    private bool KeyboardFree
    {
        get
        {
            bool escape = source is { HasEscape: true } || evdev != null;
            bool interact = source is { HasInteract: true } || engine.SeesModifiers || evdev != null || Preferences.InteractKey == InteractKey.Off;
            return escape && interact;
        }
    }

    public void Start()
    {
        if (engine.BackendName == "x11")
        {
            source = new X11Shortcuts(engine);
        }
        work.Add(() =>
        {
            source ??= Choose();
            if (source is not { HasEscape: true } || !(source.HasInteract || engine.SeesModifiers))
            {
                evdev = Evdev.TryOpen(engine, shortcuts: source == null, escape: source is not { HasEscape: true });
            }
            Log.Write($"shortcuts: {Name}");
            BindNow();
        });
        Preferences.Changed += () => work.Add(Sync);
    }

    private ShortcutSource? Choose()
    {
        foreach (var open in new Func<OverlayEngine, ShortcutSource?>[]
                 {
                     SwayShortcuts.TryOpen, HyprlandShortcuts.TryOpen, KdeShortcuts.TryOpen, PortalShortcuts.TryOpen,
                 })
        {
            try
            {
                if (open(engine) is { } found)
                {
                    return found;
                }
            }
            catch (Exception e)
            {
                Log.Write($"shortcut source unavailable: {e.Message}");
            }
        }
        return null;
    }

    private bool BindNow()
    {
        Sync();
        var (toggle, clear) = (Preferences.ToggleShortcut, Preferences.ClearShortcut);
        evdev?.Bind(toggle, clear);
        return source?.Bind(toggle, clear) ?? true;
    }

    /// <summary>Tell the overlay whether it has to watch the keyboard itself.</summary>
    private void Sync()
    {
        bool free = KeyboardFree;
        var keys = new[]
        {
            (Preferences.ToggleShortcut, new Action(() => engine.TogglePressed?.Invoke())),
            (Preferences.ClearShortcut, () => engine.ClearPressed?.Invoke()),
        };
        engine.Post(b =>
        {
            b.KeyboardHandledElsewhere = free;
            if (b is WaylandBackend wayland)
            {
                wayland.Shortcuts = keys;
            }
        });
    }

    /// <summary>Save a new shortcut if the desktop accepts it.</summary>
    public bool Apply(Shortcut s, bool isToggle)
    {
        var old = isToggle ? Preferences.ToggleShortcut : Preferences.ClearShortcut;
        Save(s, isToggle);
        if (Rebind())
        {
            return true;
        }
        Save(old, isToggle);
        Rebind();
        return false;
    }

    private static void Save(Shortcut s, bool isToggle)
    {
        if (isToggle)
        {
            Preferences.ToggleShortcut = s;
        }
        else
        {
            Preferences.ClearShortcut = s;
        }
    }

    private bool Rebind()
    {
        var done = new TaskCompletionSource<bool>();
        work.Add(() =>
        {
            bool ok = false;
            try
            {
                source?.Unbind();
                ok = BindNow();
            }
            finally
            {
                done.TrySetResult(ok);
            }
        });
        return !done.Task.Wait(4000) || done.Task.Result;
    }

    /// <summary>A new shortcut is being recorded, so the old ones must not fire.</summary>
    public void Pause(bool pause) => work.Add(() =>
    {
        source?.Unbind();
        evdev?.Unbind();
        if (!pause)
        {
            BindNow();
        }
    });

    public void SetActive(bool on)
    {
        if (work.IsAddingCompleted)
        {
            return; // quitting while the pointer is on: Dispose has already put it away
        }
        work.Add(() =>
        {
            active = on;
            evdev?.SetActive(on);
            source?.SetActive(on);
        });
    }

    public void Dispose()
    {
        work.Add(() =>
        {
            evdev?.Dispose();
            if (active)
            {
                source?.SetActive(false);
            }
            source?.Unbind();
            source?.Dispose();
        });
        work.CompleteAdding();
        thread.Join(3000);
    }
}
