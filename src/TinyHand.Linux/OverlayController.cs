using Avalonia.Threading;
using TinyHand.Overlay;

namespace TinyHand;

/// <summary>
/// The UI thread's side of the overlay: on and off, the chosen pointer, sound and settings. The
/// moment-to-moment work happens on the overlay's own thread, in <see cref="OverlayEngine"/>.
/// </summary>
internal sealed class OverlayController : IDisposable
{
    private readonly OverlayEngine engine;
    private readonly TapSound tapSound = new(Preferences.TapSound);
    private PointerStyle style = PointerStyle.Saved;

    public bool IsActive { get; private set; }
    public event Action? ActiveChanged;
    public event Action? SoundChanged;
    public event Action? ConnectionLost;

    public OverlayEngine Engine => engine;

    public OverlayController()
    {
        engine = new OverlayEngine(Connect);
        Log.Write($"overlay: {engine.BackendName}");

        engine.Tapped = tapSound.Play;
        engine.EscapePressed = () => Dispatcher.UIThread.Post(Exit);
        engine.TogglePressed = () => Dispatcher.UIThread.Post(Toggle);
        engine.ClearPressed = ClearInk;
        engine.ConnectionLost = () => Dispatcher.UIThread.Post(() => ConnectionLost?.Invoke());
        engine.Toolbar.Picked = s => Dispatcher.UIThread.Post(() => Pick(s));
        engine.Toolbar.InkPicked = c => Dispatcher.UIThread.Post(() => Preferences.InkChoice = c);
        engine.Toolbar.SoundToggled = () => Dispatcher.UIThread.Post(() => SoundOn = !SoundOn);
        engine.Toolbar.ExitClicked = () => Dispatcher.UIThread.Post(Exit);
        engine.SetStyle(style);
        SyncSound();

        Preferences.Changed += () =>
        {
            engine.PreferencesChanged();
            tapSound.Choice = Preferences.TapSound;
            SyncSound();
            var saved = PointerStyle.Saved;
            if (saved != style)
            {
                Pick(saved);
            }
        };
        CustomHands.Changed += () =>
        {
            if (PointerStyle.Find(style.Id) == null)
            {
                Pick(PointerStyle.Lavender);
            }
        };
    }

    /// <summary>TH_BACKEND=x11, wayland or xwayland picks one by hand.</summary>
    private static Backend? Connect(OverlayEngine engine)
    {
        var wanted = Environment.GetEnvironmentVariable("TH_BACKEND") ?? "";
        bool wayland = Program.Has("WAYLAND_DISPLAY"), x11 = Program.Has("DISPLAY");
        if (wayland && wanted is "" or "wayland" && WaylandBackend.TryCreate(engine) is { } native)
        {
            return native;
        }
        if (!x11)
        {
            Log.Write("this desktop has no layer-shell support and no Xwayland, so the hand can't be shown");
            return null;
        }
        return new X11Backend(engine, managed: wanted == "xwayland" || (wayland && wanted == ""));
    }

    public PointerStyle Style => style;

    /// <summary>False when no way to draw over the screen was found.</summary>
    public bool Available => engine.Available;

    public bool SoundOn
    {
        get => style.IsLaser ? Preferences.LaserSound : Preferences.HandSound;
        set
        {
            if (style.IsLaser)
            {
                Preferences.LaserSound = value;
            }
            else
            {
                Preferences.HandSound = value;
            }
        }
    }

    public void Pick(PointerStyle next)
    {
        style = next;
        engine.SetStyle(next);
        if (PointerStyle.Saved != next)
        {
            PointerStyle.Saved = next;
        }
        SyncSound();
    }

    private void SyncSound()
    {
        tapSound.Enabled = SoundOn;
        engine.SetSoundOn(SoundOn);
        SoundChanged?.Invoke();
    }

    public void Toggle()
    {
        if (IsActive)
        {
            Deactivate();
        }
        else
        {
            Activate();
        }
    }

    public void Activate()
    {
        if (IsActive || !Available)
        {
            return;
        }
        IsActive = true;
        tapSound.Hold(true);
        ActiveChanged?.Invoke();
        engine.SetActive(true);
        if (!Preferences.HintShown)
        {
            Preferences.HintShown = true;
            // Built once the overlay is up: only then is the key for real clicks certain.
            engine.ShowHint(() =>
            {
                var parts = new List<(string, string)> { ("Click", "to tap"), ("Drag", "to draw") };
                if (Preferences.InteractKey != InteractKey.Off)
                {
                    parts.Add(($"Hold {Preferences.InteractKey.Title()}", "to click for real"));
                }
                parts.Add(("Esc", "to exit"));
                return parts;
            });
        }
        Log.Write("activate");
    }

    public void Deactivate()
    {
        if (!IsActive)
        {
            return;
        }
        IsActive = false;
        Log.Write("deactivate");
        tapSound.Hold(false);
        engine.SetActive(false);
        ActiveChanged?.Invoke();
    }

    /// <summary>Clear the drawing and turn the pointer off.</summary>
    public void Exit()
    {
        ClearInk();
        Deactivate();
    }

    public void ClearInk() => engine.ClearInk();

    public void Dispose()
    {
        Deactivate();
        engine.Dispose();
        tapSound.Dispose();
    }
}
