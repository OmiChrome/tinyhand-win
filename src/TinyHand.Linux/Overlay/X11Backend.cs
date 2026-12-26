using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>
/// The overlay on X11, which allows everything Windows does. The window itself never takes the
/// mouse. Instead each button press is held for a moment by a grab on the root window, and TinyHand
/// either keeps it (a tap) or replays it to whatever is underneath, just like the Windows mouse hook.
/// The wheel is not grabbed, so scrolling always works. Everything undoes itself if TinyHand dies.
///
/// "Managed" mode is for GNOME's Wayland session, which has no overlay protocol: there the same
/// window runs through Xwayland as a transparent full-screen window that takes the mouse and keys itself.
/// </summary>
internal sealed unsafe class X11Backend : Backend
{
    private static readonly uint[] Buttons = { 1, 2, 3, 8, 9 };
    private static readonly uint[] LockVariants = { 0, 2, 16, 18 };

    private readonly bool managed;
    private readonly nint display;
    private readonly nint root;
    private readonly int xscreen;
    private readonly int xiOpcode;
    private readonly Dictionary<string, nint> atoms = new();
    private readonly Dictionary<nint, WindowKind> kinds = new();

    private nint window;
    private nint gc;
    private nint blankCursor;
    private nint visual;
    private int depth;
    private bool translucent;
    private nint image;
    private X11.ShmSegment* shm;
    private bool useShm;
    private byte* pixels;
    private int stride;
    private Damage? stale;

    private bool shown;
    private bool cursorHidden;
    private bool passThrough;
    private bool replayed;
    private int swallowed;
    private bool moved = true;
    private ScreenInfo? screen;
    private List<ScreenInfo> screens = new();
    private SKRectI[] docks = Array.Empty<SKRectI>();
    private SKRectI[] menus = Array.Empty<SKRectI>();
    private Vector2 pointer;
    private double lastFrame, lastSlowScan, lastMenuScan, lastButton, menuOpeningUntil, focusLost;
    private (int Code, uint Mask, Action Run)[] shortcuts = Array.Empty<(int, uint, Action)>();
    private bool escGrabbed;

    private enum WindowKind
    {
        Other,
        Dock,
        Menu,
    }

    public override string Name => managed ? "xwayland" : "x11";
    public override int FileDescriptor { get; }
    public override bool Translucent => translucent;
    public override bool SeesPointerWhilePassingThrough => !managed;

    public X11Backend(OverlayEngine engine, bool managed) : base(engine)
    {
        this.managed = managed;
        display = X11.XOpenDisplay(null);
        if (display == 0)
        {
            throw new InvalidOperationException("can't open the X display");
        }
        X11.WatchErrors(display);
        FileDescriptor = X11.XConnectionNumber(display);
        root = X11.XDefaultRootWindow(display);
        xscreen = X11.XDefaultScreen(display);
        int a, b;
        X11.XFixesQueryVersion(display, &a, &b);
        if (!managed)
        {
            int op, ev, error;
            if (X11.XQueryExtension(display, "XInputExtension", &op, &ev, &error) != 0)
            {
                xiOpcode = op;
                int major = 2, minor = 2;
                X11.XIQueryVersion(display, &major, &minor);
            }
        }
        shm = (X11.ShmSegment*)NativeMemory.AllocZeroed((nuint)sizeof(X11.ShmSegment));
        ReadScreens();
    }

    private nint Atom(string name)
    {
        if (!atoms.TryGetValue(name, out var atom))
        {
            atoms[name] = atom = X11.XInternAtom(display, name, 0);
        }
        return atom;
    }

    public override uint Keysym(uint code) => (uint)X11.XKeycodeToKeysym(display, (byte)(code + 8), 0);

    private bool HasCompositor => managed || X11.XGetSelectionOwner(display, Atom($"_NET_WM_CM_S{xscreen}")) != 0;

    // ---- Window ------------------------------------------------------------------------------

    private void CreateWindow()
    {
        X11.VisualInfo vi = default;
        translucent = HasCompositor && X11.XMatchVisualInfo(display, xscreen, 32, 4, &vi) != 0;
        if (translucent)
        {
            visual = vi.Visual;
            depth = 32;
        }
        else
        {
            visual = X11.XDefaultVisual(display, xscreen);
            depth = X11.XDefaultDepth(display, xscreen);
            Log.Write("no compositor is running: drawing with hard edges and no shadow");
        }
        var attributes = new X11.SetWindowAttributes
        {
            OverrideRedirect = managed ? 0 : 1,
            Colormap = X11.XCreateColormap(display, root, visual, 0),
            EventMask = managed
                ? X11.KeyPressMask | X11.KeyReleaseMask | X11.ButtonPressMask | X11.ButtonReleaseMask | X11.PointerMotionMask
                  | X11.EnterWindowMask | X11.LeaveWindowMask | X11.FocusChangeMask
                : 0,
        };
        window = X11.XCreateWindow(display, root, 0, 0, 1, 1, 0, depth, 1, visual, 0x2 | 0x8 | 0x200 | 0x800 | 0x2000, &attributes);
        X11.XStoreName(display, window, "TinyHand Overlay");
        var name = Marshal.StringToCoTaskMemUTF8("tinyhand");
        var hint = stackalloc nint[2] { name, name };
        X11.XSetClassHint(display, window, hint);
        Marshal.FreeCoTaskMem(name);
        // Tell compositors not to add their own shadow or animation around a full-screen window.
        SetCardinal("_COMPTON_SHADOW", 0);
        SetCardinal("_PICOM_SHADOW", 0);
        if (managed)
        {
            var states = new[] { Atom("_NET_WM_STATE_FULLSCREEN"), Atom("_NET_WM_STATE_ABOVE"), Atom("_NET_WM_STATE_SKIP_TASKBAR"), Atom("_NET_WM_STATE_SKIP_PAGER") };
            fixed (nint* p = states)
            {
                X11.XChangeProperty(display, window, Atom("_NET_WM_STATE"), 4, 32, 0, p, states.Length);
            }
            var undecorated = stackalloc nint[5] { 2, 0, 0, 0, 0 };
            X11.XChangeProperty(display, window, Atom("_MOTIF_WM_HINTS"), Atom("_MOTIF_WM_HINTS"), 32, 0, undecorated, 5);
            var pixmap = X11.XCreatePixmap(display, window, 1, 1, 1);
            var colour = stackalloc byte[16];
            NativeMemory.Clear(colour, 16);
            blankCursor = X11.XCreatePixmapCursor(display, pixmap, pixmap, colour, colour, 0, 0);
        }
        else
        {
            var type = Atom("_NET_WM_WINDOW_TYPE_NOTIFICATION");
            X11.XChangeProperty(display, window, Atom("_NET_WM_WINDOW_TYPE"), 4, 32, 0, &type, 1);
            // The mouse never lands on the overlay itself.
            X11.XShapeCombineRectangles(display, window, X11.ShapeInput, 0, 0, null, 0, 0, 0);
        }
        gc = X11.XCreateGC(display, window, 0, null);
    }

    private void SetCardinal(string name, nint value) =>
        X11.XChangeProperty(display, window, Atom(name), 6, 32, 0, &value, 1);

    private void DestroyWindow()
    {
        FreeImage();
        if (gc != 0)
        {
            X11.XFreeGC(display, gc);
            gc = 0;
        }
        if (window != 0)
        {
            X11.XDestroyWindow(display, window);
            window = 0;
        }
    }

    private void AllocateImage(int width, int height)
    {
        FreeImage();
        useShm = false;
        if (X11.XShmQueryExtension(display) != 0)
        {
            image = X11.XShmCreateImage(display, visual, (uint)depth, 2, null, shm, (uint)width, (uint)height);
            stride = ((int*)image)[11];
            shm->Id = Libc.shmget(0, (nuint)(stride * (long)height), 0x3C0 /* IPC_CREAT | 0700 */);
            if (shm->Id >= 0)
            {
                shm->Address = Libc.shmat(shm->Id, null, 0);
                shm->ReadOnly = 0;
                X11.LastError = 0;
                X11.XShmAttach(display, shm);
                X11.XSync(display, 0);
                useShm = X11.LastError == 0;
                Libc.shmctl(shm->Id, 0, null); // goes away once both sides let go
                if (useShm)
                {
                    pixels = (byte*)shm->Address;
                    *(byte**)(image + 16) = pixels;
                }
                else
                {
                    Libc.shmdt(shm->Address);
                }
            }
        }
        if (!useShm)
        {
            stride = width * 4;
            pixels = (byte*)NativeMemory.AllocZeroed((nuint)(stride * (long)height));
            image = X11.XCreateImage(display, visual, (uint)depth, 2, 0, pixels, (uint)width, (uint)height, 32, stride);
        }
        stale = new Damage(width, height);
        stale.AddAll();
    }

    private void FreeImage()
    {
        if (pixels == null)
        {
            return;
        }
        if (useShm)
        {
            X11.XShmDetach(display, shm);
            X11.XSync(display, 0);
            Libc.shmdt(shm->Address);
        }
        else
        {
            NativeMemory.Free(pixels);
        }
        pixels = null;
        X11.XFree((void*)image);
        image = 0;
        stale = null;
    }

    private void MoveTo(ScreenInfo next)
    {
        bool resized = screen == null || pixels == null || screen.Width != next.Width || screen.Height != next.Height;
        screen = next;
        X11.XMoveResizeWindow(display, window, next.X, next.Y, (uint)next.Width, (uint)next.Height);
        if (resized)
        {
            AllocateImage(next.Width, next.Height);
        }
        else
        {
            stale!.AddAll();
        }
    }

    // ---- On and off --------------------------------------------------------------------------

    public override void Show()
    {
        if (window == 0 || translucent != HasCompositor)
        {
            DestroyWindow();
            CreateWindow();
        }
        shown = true;
        screen = null;
        swallowed = 0;
        replayed = false;
        passThrough = false;
        moved = true;
        lastSlowScan = lastMenuScan = 0;
        focusLost = 0;
        CheckAltClick();
        Upkeep(Engine.Now);
        Track();
        if (!managed)
        {
            GrabButtons();
            SelectRaw(true);
        }
        if (!translucent)
        {
            // Nothing to see until the first frame is drawn, or the whole screen would flash black.
            X11.XShapeCombineRectangles(display, window, X11.ShapeBounding, 0, 0, null, 0, 0, 0);
        }
        X11.XMapRaised(display, window);
        if (managed)
        {
            Activate();
        }
        X11.XFlush(display);
    }

    public override void Hide()
    {
        shown = false;
        if (!managed)
        {
            foreach (var b in Buttons)
            {
                X11.XUngrabButton(display, b, X11.AnyModifier, root);
            }
            X11.XUngrabPointer(display, 0);
            SelectRaw(false);
            GrabEscape(false);
        }
        X11.XUnmapWindow(display, window);
        FreeImage();
        X11.XFlush(display);
    }

    private void GrabButtons()
    {
        const uint mask = (uint)(X11.ButtonPressMask | X11.ButtonReleaseMask | X11.PointerMotionMask);
        foreach (var b in Buttons)
        {
            X11.LastError = 0;
            X11.XGrabButton(display, b, X11.AnyModifier, root, 0, mask, 0, 1, 0, 0);
            X11.XSync(display, 0);
            if (X11.LastError == 0)
            {
                continue;
            }
            // Something else (usually the window manager) owns one combination: take all the others.
            Log.Write($"button {b} is partly taken by another program");
            for (uint m = 0; m < 256; m++)
            {
                X11.XGrabButton(display, b, m, root, 0, mask, 0, 1, 0, 0);
            }
        }
        X11.XSync(display, 0);
    }

    /// <summary>
    /// Xfce, Cinnamon, MATE, Openbox and others move windows with Alt+click, so there Alt can't be the
    /// key for real clicks. The only way to find out is to ask for the same grab and be refused.
    /// </summary>
    private void CheckAltClick()
    {
        if (managed)
        {
            return;
        }
        bool taken = false;
        foreach (var client in Property(root, "_NET_CLIENT_LIST").TakeLast(3))
        {
            // The window manager may hold it on the window itself or on the frame around it.
            for (nint w = client; w != 0 && w != root && !taken;)
            {
                X11.LastError = 0;
                X11.XGrabButton(display, 1, 8, w, 0, (uint)X11.ButtonPressMask, 1, 1, 0, 0);
                X11.XSync(display, 0);
                taken = X11.LastError == 10; // BadAccess
                if (!taken)
                {
                    X11.XUngrabButton(display, 1, 8, w);
                }
                nint r, parent;
                nint* children;
                uint count;
                if (X11.XQueryTree(display, w, &r, &parent, &children, &count) == 0)
                {
                    break;
                }
                if (children != null)
                {
                    X11.XFree(children);
                }
                w = parent;
            }
        }
        Preferences.DefaultInteractKey = taken ? InteractKey.Ctrl : InteractKey.Alt;
        if (taken)
        {
            Log.Write("the window manager uses Alt+click; hold Ctrl to click for real instead");
        }
    }

    private void SelectRaw(bool on)
    {
        if (xiOpcode == 0)
        {
            return;
        }
        var bits = stackalloc byte[4];
        *(int*)bits = on ? 1 << X11.XI_RawMotion | 1 << X11.XI_RawButtonRelease : 0;
        var mask = new X11.InputMask { Device = 1 /* all master devices */, Length = 4, Mask = bits };
        X11.XISelectEvents(display, root, &mask, 1);
    }

    public override void ShowCursor(bool show)
    {
        if (managed)
        {
            if (show)
            {
                X11.XUndefineCursor(display, window);
            }
            else
            {
                X11.XDefineCursor(display, window, blankCursor);
            }
            return;
        }
        if (show == !cursorHidden)
        {
            return;
        }
        cursorHidden = !show;
        if (show)
        {
            X11.XFixesShowCursor(display, root);
        }
        else
        {
            X11.XFixesHideCursor(display, root);
        }
    }

    public override void SetPassThrough(bool on)
    {
        if (on == passThrough)
        {
            return;
        }
        passThrough = on;
        if (managed)
        {
            if (on)
            {
                X11.XShapeCombineRectangles(display, window, X11.ShapeInput, 0, 0, null, 0, 0, 0);
            }
            else
            {
                X11.XShapeCombineMask(display, window, X11.ShapeInput, 0, 0, 0, 0);
                Activate();
            }
        }
    }

    /// <summary>Ask the window manager for the keyboard (managed mode).</summary>
    private void Activate()
    {
        var e = stackalloc nint[24];
        NativeMemory.Clear(e, 24 * 8);
        *(int*)e = 33; // ClientMessage
        e[4] = window;
        e[5] = Atom("_NET_ACTIVE_WINDOW");
        *(int*)(e + 6) = 32;
        e[7] = 2;
        X11.XSendEvent(display, root, 0, 1 << 19 | 1 << 20, e);
    }

    // ---- Events ------------------------------------------------------------------------------

    public override void Pump()
    {
        var e = stackalloc byte[256];
        while (X11.XPending(display) > 0)
        {
            X11.XNextEvent(display, e);
            switch (*(int*)e)
            {
                case X11.ButtonPress:
                    OnPress(e);
                    break;
                case X11.ButtonRelease:
                    OnRelease(*(int*)(e + 72), *(int*)(e + 76), *(uint*)(e + 84));
                    break;
                case X11.MotionNotify when swallowed > 0:
                    Place(*(int*)(e + 72), *(int*)(e + 76));
                    break;
                case X11.MotionNotify:
                case X11.EnterNotify:
                    moved = true;
                    break;
                case X11.LeaveNotify:
                    if (managed && swallowed == 0)
                    {
                        Engine.PointerGone();
                    }
                    break;
                case X11.KeyPress:
                    OnKey(*(uint*)(e + 84), *(uint*)(e + 80), true);
                    break;
                case X11.KeyRelease:
                    OnKey(*(uint*)(e + 84), *(uint*)(e + 80), false);
                    break;
                case X11.FocusOut:
                    focusLost = Engine.Now;
                    break;
                case X11.GenericEvent when *(int*)(e + 32) == xiOpcode && xiOpcode != 0:
                    moved = true;
                    if (*(int*)(e + 36) == X11.XI_RawButtonRelease && replayed)
                    {
                        replayed = false;
                        Engine.InteractPress(false);
                    }
                    break;
            }
        }
        // During a drag the events say where the line goes; the pointer itself may already be further.
        if (shown && moved && swallowed == 0)
        {
            Track();
        }
        X11.XFlush(display);
    }

    /// <summary>Read where the pointer is and whether the interact key is down.</summary>
    private void Track()
    {
        moved = false;
        nint r, child;
        int x, y, wx, wy;
        uint mask;
        if (!shown || X11.XQueryPointer(display, root, &r, &child, &x, &y, &wx, &wy, &mask) == 0)
        {
            return;
        }
        Place(x, y);
        if (!managed)
        {
            uint key = Preferences.InteractKey.Mask();
            Engine.SetInteracting(key != 0 && (mask & key) != 0);
        }
    }

    private void Place(int x, int y)
    {
        var at = screens.FirstOrDefault(s => x >= s.X && y >= s.Y && x < s.X + s.Width && y < s.Y + s.Height) ?? screen ?? screens[0];
        if (screen == null || at.Id != screen.Id)
        {
            MoveTo(at);
            lastSlowScan = 0;
        }
        pointer = new Vector2(x, y);
        Engine.PointerAt(at, new Vector2(x - at.X, y - at.Y));
    }

    private bool InRealThing(int x, int y) => docks.Any(d => d.Contains(x, y)) || menus.Any(m => m.Contains(x, y));

    public override bool OverRealThings =>
        !managed && (InRealThing((int)pointer.X, (int)pointer.Y) || Engine.Now < menuOpeningUntil);

    private void OnPress(byte* e)
    {
        int x = *(int*)(e + 72), y = *(int*)(e + 76);
        uint state = *(uint*)(e + 80), button = *(uint*)(e + 84);
        if (button is >= 4 and <= 7)
        {
            return; // the wheel (managed mode only; otherwise it is never ours)
        }
        lastButton = Engine.Now;
        if (!managed && swallowed == 0)
        {
            uint key = Preferences.InteractKey.Mask();
            bool interact = key != 0 && (state & key) != 0;
            Engine.SetInteracting(interact); // the key may have been let go since the last look at it
            if (interact || passThrough || InRealThing(x, y))
            {
                X11.XAllowEvents(display, X11.ReplayPointer, 0);
                if (interact)
                {
                    replayed = true;
                    Engine.InteractPress(true);
                }
                else if (docks.Any(d => d.Contains(x, y)))
                {
                    // A click on a panel may open a menu; let the next clicks through too.
                    menuOpeningUntil = Engine.Now + 1;
                }
                return;
            }
            X11.XAllowEvents(display, X11.AsyncPointer, 0);
        }
        Place(x, y);
        if (swallowed++ == 0)
        {
            Engine.ButtonDown();
        }
    }

    private void OnRelease(int x, int y, uint button)
    {
        if (button is >= 4 and <= 7 || swallowed == 0)
        {
            return;
        }
        lastButton = Engine.Now;
        if (--swallowed == 0)
        {
            Place(x, y);
            Engine.ButtonUp();
            moved = true;
        }
    }

    // ---- Keys --------------------------------------------------------------------------------

    private void OnKey(uint code, uint state, bool down)
    {
        if (managed)
        {
            foreach (var sym in new[] { Keys.AltL, Keys.AltR, Keys.ControlL, Keys.ControlR, Keys.ShiftL, Keys.ShiftR })
            {
                if (Preferences.InteractKey.Matches(sym) && X11.XKeysymToKeycode(display, (nint)sym) == code)
                {
                    Engine.SetInteracting(down);
                    return;
                }
            }
        }
        if (!down)
        {
            return;
        }
        state &= 1 | 4 | 8 | 64;
        if (shown && state == 0 && code == X11.XKeysymToKeycode(display, (nint)Keys.Escape))
        {
            Engine.EscapePressed?.Invoke();
            return;
        }
        foreach (var s in shortcuts)
        {
            if (s.Code == code && s.Mask == state)
            {
                s.Run();
                return;
            }
        }
    }

    private bool Grab(int code, uint mask, bool on)
    {
        X11.LastError = 0;
        foreach (var locks in LockVariants)
        {
            if (on)
            {
                X11.XGrabKey(display, code, mask | locks, root, 0, 1, 1);
            }
            else
            {
                X11.XUngrabKey(display, code, mask | locks, root);
            }
        }
        X11.XSync(display, 0);
        return X11.LastError == 0;
    }

    private void GrabEscape(bool on)
    {
        if (on != escGrabbed)
        {
            escGrabbed = on;
            Grab(X11.XKeysymToKeycode(display, (nint)Keys.Escape), 0, on);
        }
    }

    public override bool? RegisterShortcuts(Shortcut toggle, Shortcut clear)
    {
        if (managed)
        {
            return null;
        }
        UnregisterShortcuts();
        bool ok = true;
        var list = new List<(int, uint, Action)>();
        foreach (var (s, run) in new[] { (toggle, (Action)(() => Engine.TogglePressed?.Invoke())), (clear, () => Engine.ClearPressed?.Invoke()) })
        {
            int code = X11.XKeysymToKeycode(display, (nint)Keys.Normalize(s.Vk));
            uint mask = Keys.Mask(s.Modifiers);
            if (code == 0 || !Grab(code, mask, true))
            {
                Log.Write($"shortcut {s.Display} is taken by another program");
                ok = false;
                if (code != 0)
                {
                    Grab(code, mask, false);
                }
                continue;
            }
            list.Add((code, mask, run));
        }
        shortcuts = list.ToArray();
        return ok;
    }

    public override void UnregisterShortcuts()
    {
        foreach (var s in shortcuts)
        {
            Grab(s.Code, s.Mask, false);
        }
        shortcuts = Array.Empty<(int, uint, Action)>();
    }

    // ---- Panels, menus, screens --------------------------------------------------------------

    public override void Upkeep(double now)
    {
        moved = true; // catches the interact key, which makes no mouse events
        if (managed)
        {
            // Clicking an app took the keyboard, so the key's release can't be seen: end by itself.
            if (Engine.IsInteracting && focusLost > 0 && now - focusLost > 1.5)
            {
                focusLost = 0;
                Engine.SetInteracting(false);
            }
        }
        if (now - lastSlowScan > 1)
        {
            lastSlowScan = now;
            ReadScreens();
            if (!managed)
            {
                docks = FindDocks();
            }
            ApplyWorkAreas();
            if (window != 0 && screen != null)
            {
                X11.XRaiseWindow(display, window);
            }
        }
        if (managed)
        {
            return;
        }
        bool likely = menus.Length > 0 || now < menuOpeningUntil || now - lastButton < 2 || OverRealThings;
        if (now - lastMenuScan > (likely ? 0.05 : 0.25))
        {
            lastMenuScan = now;
            menus = FindMenus();
        }
        GrabEscape(shown && menus.Length == 0 && !passThrough);
    }

    private void ReadScreens()
    {
        float scale = 1;
        var dpi = Marshal.PtrToStringUTF8(X11.XGetDefault(display, "Xft", "dpi"));
        if (dpi != null && double.TryParse(dpi, System.Globalization.CultureInfo.InvariantCulture, out var value) && value >= 48)
        {
            scale = (float)(value / 96);
        }
        double hz = 60;
        var config = X11.XRRGetScreenInfo(display, root);
        if (config != 0)
        {
            hz = X11.XRRConfigCurrentRate(config);
            X11.XRRFreeScreenConfigInfo(config);
            if (hz < 24)
            {
                hz = 60;
            }
        }
        X11.WindowAttributes a;
        X11.XGetWindowAttributes(display, root, &a);
        var list = new List<ScreenInfo>();
        int count;
        var monitors = X11.XRRGetMonitors(display, root, 1, &count);
        for (int i = 0; monitors != null && i < count; i++)
        {
            var m = monitors[i];
            // Xvfb can announce a monitor that is larger than its screen; only what is inside gets shown.
            int w = Math.Min(m.Width, a.Width - m.X), h = Math.Min(m.Height, a.Height - m.Y);
            if (w > 0 && h > 0)
            {
                list.Add(new ScreenInfo(m.Name, m.X, m.Y, w, h, h, scale, hz));
            }
        }
        if (monitors != null)
        {
            X11.XRRFreeMonitors(monitors);
        }
        if (list.Count == 0)
        {
            list.Add(new ScreenInfo(1, 0, 0, a.Width, a.Height, a.Height, scale, hz));
        }
        screens = list;
    }

    /// <summary>Keep the toolbar above a panel along the bottom edge.</summary>
    private void ApplyWorkAreas()
    {
        screens = screens.Select(s =>
        {
            int bottom = s.Height;
            foreach (var d in docks)
            {
                int left = Math.Max(d.Left, s.X), right = Math.Min(d.Right, s.X + s.Width);
                if (right - left > s.Width * 0.4 && d.Bottom >= s.Y + s.Height - 4 && d.Top > s.Y + s.Height / 2)
                {
                    bottom = Math.Min(bottom, d.Top - s.Y);
                }
            }
            return s with { WorkBottom = bottom };
        }).ToList();
        if (screen != null && screens.FirstOrDefault(s => s.Id == screen.Id) is { } now && now != screen)
        {
            MoveTo(now);
            Engine.ScreenChanged(now);
        }
    }

    private nint[] Children()
    {
        nint r, parent;
        nint* list;
        uint count;
        if (X11.XQueryTree(display, root, &r, &parent, &list, &count) == 0 || list == null)
        {
            return Array.Empty<nint>();
        }
        var result = new Span<nint>(list, (int)count).ToArray();
        X11.XFree(list);
        return result;
    }

    private nint[] Property(nint w, string name)
    {
        nint type;
        int format;
        nuint count, after;
        void* data;
        if (X11.XGetWindowProperty(display, w, Atom(name), 0, 4096, 0, 0, &type, &format, &count, &after, &data) != 0 || data == null)
        {
            return Array.Empty<nint>();
        }
        var result = format == 32 ? new Span<nint>(data, (int)count).ToArray() : Array.Empty<nint>();
        X11.XFree(data);
        return result;
    }

    private WindowKind Kind(nint w)
    {
        if (!kinds.TryGetValue(w, out var kind))
        {
            var types = Property(w, "_NET_WM_WINDOW_TYPE");
            kind = types.Contains(Atom("_NET_WM_WINDOW_TYPE_DOCK")) ? WindowKind.Dock
                : types.Any(t => t == Atom("_NET_WM_WINDOW_TYPE_MENU") || t == Atom("_NET_WM_WINDOW_TYPE_POPUP_MENU")
                                 || t == Atom("_NET_WM_WINDOW_TYPE_DROPDOWN_MENU") || t == Atom("_NET_WM_WINDOW_TYPE_COMBO")) ? WindowKind.Menu
                : WindowKind.Other;
            kinds[w] = kind;
        }
        return kind;
    }

    private SKRectI? Visible(nint w)
    {
        X11.WindowAttributes a;
        if (X11.XGetWindowAttributes(display, w, &a) == 0 || a.MapState != 2)
        {
            return null;
        }
        int x, y;
        nint child;
        X11.XTranslateCoordinates(display, w, root, 0, 0, &x, &y, &child);
        return new SKRectI(x, y, x + a.Width, y + a.Height);
    }

    private SKRectI[] FindDocks()
    {
        kinds.Clear(); // window ids get reused
        return Children().Concat(Property(root, "_NET_CLIENT_LIST")).Distinct()
            .Where(w => w != window && Kind(w) == WindowKind.Dock).Select(Visible).OfType<SKRectI>().ToArray();
    }

    private SKRectI[] FindMenus() =>
        Children().Where(w => w != window && Kind(w) == WindowKind.Menu).Select(Visible).OfType<SKRectI>().ToArray();

    // ---- Frames ------------------------------------------------------------------------------

    public override bool ReadyForFrame(double now) => shown && now - lastFrame >= 0.9 / Math.Clamp(screen?.Hz ?? 60, 30, 360);

    public override FrameTarget? BeginFrame(Damage damage)
    {
        if (pixels == null || stale == null || screen == null)
        {
            return null;
        }
        stale.Add(damage);
        return new FrameTarget((IntPtr)pixels, stride, screen.Width, screen.Height, stale);
    }

    public override void EndFrame(Damage damage)
    {
        if (!translucent)
        {
            ShapeToPixels();
        }
        foreach (var r in damage.Rects())
        {
            if (useShm)
            {
                X11.XShmPutImage(display, window, gc, image, r.Left, r.Top, r.Left, r.Top, (uint)r.Width, (uint)r.Height, 0);
            }
            else
            {
                X11.XPutImage(display, window, gc, image, r.Left, r.Top, r.Left, r.Top, (uint)r.Width, (uint)r.Height);
            }
        }
        // The server must be done reading before the next frame is drawn into the same memory.
        X11.XSync(display, 0);
        lastFrame = Engine.Now;
    }

    /// <summary>Without a compositor, cut the window to the outline of what is drawn.</summary>
    private void ShapeToPixels()
    {
        int w = screen!.Width, h = screen.Height;
        var rects = new List<X11.Rectangle>();
        for (int y = 0; y < h; y++)
        {
            var row = new ReadOnlySpan<uint>(pixels + (long)y * stride, w);
            int x = 0;
            while (x < w)
            {
                int skip = row[x..].IndexOfAnyExcept(0u);
                if (skip < 0)
                {
                    break;
                }
                x += skip;
                if (row[x] >> 24 < 128)
                {
                    x++;
                    continue;
                }
                int start = x;
                while (x < w && row[x] >> 24 >= 128)
                {
                    x++;
                }
                rects.Add(new X11.Rectangle { X = (short)start, Y = (short)y, Width = (ushort)(x - start), Height = 1 });
            }
        }
        fixed (X11.Rectangle* p = CollectionsMarshal.AsSpan(rects))
        {
            X11.XShapeCombineRectangles(display, window, X11.ShapeBounding, 0, 0, p, rects.Count, 0, 3);
        }
    }

    public override void Dispose()
    {
        ShowCursor(true);
        DestroyWindow();
        X11.XCloseDisplay(display);
    }
}
