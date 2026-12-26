using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>A screen, in its own physical pixels. <see cref="WorkBottom"/> stops above a bottom panel.</summary>
internal sealed record ScreenInfo(long Id, int X, int Y, int Width, int Height, int WorkBottom, float Scale, double Hz)
{
    public string Describe => $"{Width}x{Height}+{X}+{Y} scale={Scale:0.##} {Hz:0}Hz";
}

/// <summary>Memory to draw one frame into (premultiplied BGRA). Stale says what is out of date in it.</summary>
internal readonly record struct FrameTarget(IntPtr Pixels, int Stride, int Width, int Height, Damage Stale);

/// <summary>
/// What the overlay needs from the display server. X11 and Wayland give an app very different
/// powers, so each has its own way of catching clicks, hiding the cursor and watching keys.
/// Overlay thread only.
/// </summary>
internal abstract class Backend : IDisposable
{
    protected OverlayEngine Engine { get; }

    protected Backend(OverlayEngine engine) => Engine = engine;

    public abstract string Name { get; }
    public abstract int FileDescriptor { get; }
    public virtual bool Broken => false;

    /// <summary>False when the pointer can't be followed while clicks go to the app underneath (Wayland).</summary>
    public virtual bool SeesPointerWhilePassingThrough => true;
    /// <summary>False without a compositor: pixels are either there or not.</summary>
    public virtual bool Translucent => true;

    /// <summary>Send queued requests and handle events that are already here.</summary>
    public abstract void Pump();
    /// <summary>Regular upkeep while on (about every 30 ms): panels, menus, staying on top.</summary>
    public virtual void Upkeep(double now) { }

    public abstract void Show();
    public abstract void Hide();

    /// <summary>The previous frame is on screen and another may be drawn.</summary>
    public abstract bool ReadyForFrame(double now);
    public abstract FrameTarget? BeginFrame(Damage damage);
    public abstract void EndFrame(Damage damage);

    /// <summary>Let every click through to the apps, or catch them again.</summary>
    public abstract void SetPassThrough(bool on);
    public abstract void ShowCursor(bool show);

    /// <summary>The pointer is over a panel or an open menu, where clicks are real.</summary>
    public virtual bool OverRealThings => false;

    /// <summary>Grab shortcuts directly (X11). Null when that is somebody else's job.</summary>
    public virtual bool? RegisterShortcuts(Shortcut toggle, Shortcut clear) => null;
    public virtual void UnregisterShortcuts() { }

    /// <summary>The keysym of a kernel key code, in the user's keyboard layout.</summary>
    public virtual uint Keysym(uint code) => 0;

    /// <summary>Esc and the interact key already arrive another way, so don't take the keyboard for them.</summary>
    public virtual bool KeyboardHandledElsewhere { get; set; }

    /// <summary>The desktop tells this app when Shift, Ctrl, Alt or Super go down, whichever app has the keyboard.</summary>
    public virtual bool SeesModifiers => false;

    public abstract void Dispose();
}
