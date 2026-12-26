using System.Numerics;
using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>
/// The overlay on Wayland, through the layer-shell protocol (KDE Plasma, Hyprland, Sway, niri, COSMIC,
/// labwc, Wayfire...). Wayland has no way to look at other apps' clicks, so the overlay takes the
/// mouse itself, on every screen, and opens up completely while the interact key is held.
/// Panels keep working: their part of the screen is left out.
///
/// Each screen has two surfaces. One is only looked at: the hand, the ink and the toolbar. The other is
/// invisible and takes the mouse; it goes away while the interact key is held. (Changing the input area
/// of a single surface isn't enough: several compositors only notice once the mouse moves.)
/// </summary>
internal sealed unsafe class WaylandBackend : Backend
{
    private readonly WaylandConnection wl;
    private readonly Dictionary<uint, (string Name, uint Version)> globals = new();
    private readonly List<Output> outputs = new();
    private readonly Xkb xkb = new();

    private uint compositor, shmGlobal, seat, layerShell, viewporter, fractional;
    private uint seatVersion;
    private uint pointerObject, keyboard, touch, keyState;
    private uint desktopModifiers;
    private uint enterSerial;

    private bool shown;
    private bool passThrough;
    private bool touching;
    private Output? under;          // the output whose overlay has the pointer
    private Output? drawnOn;        // the output the hand and toolbar are on
    private int buttonsDown;
    private bool frameWaiting;
    private double frameAsked;
    private (Shortcut Shortcut, Action Run)[] shortcuts = Array.Empty<(Shortcut, Action)>();

    /// <summary>Keyboard shortcuts seen while TinyHand has the keyboard.</summary>
    public (Shortcut Shortcut, Action Run)[] Shortcuts { set => shortcuts = value; }

    public override uint Keysym(uint code) => xkb.Keysym(code);

    public override string Name => "wayland";
    public override int FileDescriptor => wl.FileDescriptor;
    public override bool Broken => wl.Broken;
    public override bool SeesPointerWhilePassingThrough => false;

    private sealed class Buffer
    {
        public uint Id, Pool;
        public byte* Data;
        public nuint Size;
        public int Width, Height;
        public bool Busy;
        public required Damage Stale;
    }

    private sealed class Output
    {
        public uint Global, Object;
        public string Name = "";
        public int IntegerScale = 1;
        public double Hz = 60;

        // The overlay on this output
        public uint Surface, Layer, Viewport, FractionalScale;
        public int Width, Height;           // logical
        public double Scale = 1;
        public bool Configured;
        public readonly List<Buffer> Buffers = new();
        public Buffer? Blank;
        public ScreenInfo? Info;

        // The invisible surface that takes the mouse, over the part without panels
        public uint Catcher, CatcherLayer, CatcherViewport;
        public Buffer? CatcherBlank;
        public bool Catching;
        public SKSizeI Usable;
        public SKRectI Work;                // logical
        public bool WorkKnown;

        // Finding out where that part is: see StartProbe
        public uint Probe, ProbeLayer, ProbeViewport;
        public Buffer? ProbeBlank;
        public Vector2 CatcherPoint;
        public int ProbeTries;
        public (SKSizeI Full, SKSizeI Usable, SKPointI Offset)? Remembered;

        // See Nudge
        public uint Nudger, NudgerLayer, NudgerViewport;
        public Buffer? NudgerBlank;
    }

    /// <summary>Null when this compositor has no layer-shell (GNOME).</summary>
    public static WaylandBackend? TryCreate(OverlayEngine engine)
    {
        WaylandConnection connection;
        try
        {
            connection = new WaylandConnection();
        }
        catch (Exception e)
        {
            Log.Write($"no Wayland connection: {e.Message}");
            return null;
        }
        var backend = new WaylandBackend(engine, connection);
        if (backend.compositor != 0 && backend.shmGlobal != 0 && backend.layerShell != 0 && !connection.Broken)
        {
            return backend;
        }
        Log.Write("this Wayland compositor has no layer-shell");
        connection.Dispose();
        return null;
    }

    private WaylandBackend(OverlayEngine engine, WaylandConnection connection) : base(engine)
    {
        wl = connection;
        uint registry = wl.NewId((op, a) => OnRegistry(op, a));
        wl.Send(WaylandConnection.Display, 1, registry);
        registryId = registry;
        wl.Roundtrip();
        wl.Roundtrip();
    }

    private uint registryId;

    // ---- Globals -----------------------------------------------------------------------------

    private uint Bind(uint name, string type, uint version, WlHandler? handler = null)
    {
        uint id = wl.NewId(handler);
        wl.Send(registryId, 0, name, type, version, id);
        return id;
    }

    private void OnRegistry(int op, WlReader a)
    {
        uint name = a.U();
        if (op == 1)
        {
            if (outputs.FirstOrDefault(o => o.Global == name) is { } gone)
            {
                outputs.Remove(gone);
                if (shown)
                {
                    HideOn(gone);
                }
            }
            return;
        }
        var type = a.S();
        uint version = a.U();
        globals[name] = (type, version);
        switch (type)
        {
            case "wl_compositor":
                compositor = Bind(name, type, Math.Min(version, 4));
                break;
            case "wl_shm":
                shmGlobal = Bind(name, type, 1);
                break;
            case "zwlr_layer_shell_v1":
                layerShell = Bind(name, type, Math.Min(version, 4));
                break;
            case "wp_viewporter":
                viewporter = Bind(name, type, 1);
                break;
            case "wp_fractional_scale_manager_v1":
                fractional = Bind(name, type, 1);
                break;
            case "org_kde_kwin_keystate" when version >= 5: // since then it knows the modifiers
                keyState = Bind(name, type, 5, OnKeyState);
                break;
            case "wl_seat" when seat == 0:
                seatVersion = Math.Min(version, 5);
                seat = Bind(name, type, seatVersion, OnSeat);
                break;
            case "wl_output":
                var output = new Output { Global = name };
                output.Object = Bind(name, type, Math.Min(version, 4), (o, r) => OnOutput(output, o, r));
                outputs.Add(output);
                if (shown)
                {
                    ShowOn(output);
                }
                break;
        }
    }

    private void OnOutput(Output o, int op, WlReader a)
    {
        switch (op)
        {
            case 1: // mode
                uint flags = a.U();
                a.I();
                a.I();
                int mhz = a.I();
                if ((flags & 1) != 0 && mhz > 0)
                {
                    o.Hz = mhz / 1000.0;
                }
                break;
            case 3:
                o.IntegerScale = Math.Max(1, a.I());
                break;
            case 4:
                o.Name = a.S();
                break;
        }
    }

    /// <summary>KDE says which modifiers are held, whichever app has the keyboard.</summary>
    private void OnKeyState(int op, WlReader a)
    {
        uint mask = a.U() switch { 3 => 8, 4 => 4, 5 => 1, 6 => 64, _ => 0u };
        bool down = a.U() == 3;
        if (mask == 0 || down == ((desktopModifiers & mask) != 0))
        {
            return;
        }
        desktopModifiers ^= mask;
        if (mask == Preferences.InteractKey.Mask())
        {
            Engine.SetInteracting(down);
        }
    }

    public override bool SeesModifiers => keyState != 0;

    private void OnSeat(int op, WlReader a)
    {
        if (op != 0)
        {
            return;
        }
        uint caps = a.U();
        if ((caps & 1) != 0 && pointerObject == 0)
        {
            pointerObject = wl.NewId(OnPointer);
            wl.Send(seat, 0, pointerObject);
        }
        if ((caps & 2) != 0 && keyboard == 0)
        {
            keyboard = wl.NewId(OnKeyboard);
            wl.Send(seat, 1, keyboard);
        }
        if ((caps & 4) != 0 && touch == 0)
        {
            touch = wl.NewId(OnTouch);
            wl.Send(seat, 2, touch);
        }
    }

    // ---- Surfaces ----------------------------------------------------------------------------

    private (uint Surface, uint Layer) MakeLayer(Output o, int exclusiveZone, WlHandler surfaceEvents, WlHandler layerEvents)
    {
        uint surface = wl.NewId(surfaceEvents);
        wl.Send(compositor, 0, surface);
        uint layer = wl.NewId(layerEvents);
        wl.Send(layerShell, 0, layer, surface, o.Object, 3 /* overlay */, "tinyhand");
        wl.Send(layer, 1, 15);               // anchored to all edges
        wl.Send(layer, 2, exclusiveZone);
        return (surface, layer);
    }

    private void ShowOn(Output o)
    {
        o.Configured = o.WorkKnown = false;
        o.Info = null;
        o.Scale = o.IntegerScale;
        (o.Surface, o.Layer) = MakeLayer(o, -1, (_, _) => { }, (op, a) =>
        {
            if (op == 1)
            {
                Log.Write($"the compositor closed the overlay on {o.Name}");
                HideOn(o);
                return;
            }
            uint serial = a.U();
            int w = a.I(), h = a.I();
            wl.Send(o.Layer, 6, serial);
            bool first = !o.Configured;
            o.Configured = true;
            if (first || w != o.Width || h != o.Height)
            {
                (o.Width, o.Height) = (w, h);
                o.WorkKnown = false;
                o.Info = null;
                if (o == drawnOn)
                {
                    Use(o);
                }
                else
                {
                    ShowBlank(o);
                }
                StartCatching(o);
            }
        });
        TakeNoInput(o.Surface);
        if (viewporter != 0)
        {
            o.Viewport = wl.NewId();
            wl.Send(viewporter, 1, o.Viewport, o.Surface);
            if (fractional != 0)
            {
                o.FractionalScale = wl.NewId((_, a) =>
                {
                    double scale = a.U() / 120.0;
                    if (scale != o.Scale)
                    {
                        o.Scale = scale;
                        o.Info = null;
                        if (o == drawnOn && o.Configured)
                        {
                            Use(o);
                        }
                    }
                });
                wl.Send(fractional, 1, o.FractionalScale, o.Surface);
            }
        }
        SetKeyboard(o);
        wl.Send(o.Surface, 6);
    }

    /// <summary>While the pointer is on the keyboard comes here, if Esc can't be seen any other way.</summary>
    private void SetKeyboard(Output o) => wl.Send(o.Layer, 4, KeyboardHandledElsewhere ? 0 : 1);

    private bool keyboardElsewhere;

    /// <summary>The desktop's shortcuts can become ready after the overlay is already up.</summary>
    public override bool KeyboardHandledElsewhere
    {
        get => keyboardElsewhere;
        set
        {
            if (value == keyboardElsewhere)
            {
                return;
            }
            keyboardElsewhere = value;
            foreach (var o in outputs.Where(o => o.Layer != 0))
            {
                SetKeyboard(o);
                wl.Send(o.Surface, 6);
            }
        }
    }

    private void TakeNoInput(uint surface)
    {
        uint nowhere = wl.NewId();
        wl.Send(compositor, 1, nowhere);
        wl.Send(surface, 5, nowhere);
        wl.Send(nowhere, 0);
        wl.Forget(nowhere);
    }

    private void HideOn(Output o)
    {
        StopCatching(o);
        if (o == drawnOn)
        {
            drawnOn = null;
            frameWaiting = false;
        }
        Destroy(ref o.FractionalScale, 0);
        Destroy(ref o.Viewport, 0);
        Destroy(ref o.Layer, 7);
        Destroy(ref o.Surface, 0);
        FreeBuffers(o);
        Free(ref o.Blank);
        o.Configured = false;
    }

    private void Destroy(ref uint id, int opcode)
    {
        if (id != 0)
        {
            wl.Send(id, opcode);
            wl.Forget(id);
            id = 0;
        }
    }

    public override void Show()
    {
        shown = true;
        passThrough = false;
        buttonsDown = 0;
        touching = false;
        foreach (var o in outputs.ToList())
        {
            ShowOn(o);
        }
        if (outputs.Count == 1)
        {
            drawnOn = outputs[0];
        }
        wl.Flush();
    }

    public override void Hide()
    {
        shown = false;
        foreach (var o in outputs)
        {
            HideOn(o);
        }
        wl.Flush();
    }

    public override void SetPassThrough(bool on)
    {
        if (on == passThrough)
        {
            return;
        }
        passThrough = on;
        foreach (var o in outputs)
        {
            if (on)
            {
                StopCatching(o);
            }
            else if (o.Configured)
            {
                StartCatching(o);
            }
        }
        wl.Flush();
    }

    /// <summary>The cursor belongs to whichever surface it is over: ours has none, everyone else's is untouched.</summary>
    public override void ShowCursor(bool show) { }

    // ---- Taking the mouse --------------------------------------------------------------------

    private void StartCatching(Output o)
    {
        StopCatching(o);
        if (passThrough)
        {
            return;
        }
        (o.Catcher, o.CatcherLayer) = MakeLayer(o, 0, (_, _) => { }, (op, a) =>
        {
            if (op == 1)
            {
                StopCatching(o);
                return;
            }
            uint serial = a.U();
            var usable = new SKSizeI(a.I(), a.I());
            wl.Send(o.CatcherLayer, 6, serial);
            if (o.Catching && usable == o.Usable)
            {
                return;
            }
            if (usable != o.Usable)
            {
                o.Usable = usable;
                o.ProbeTries = 0;
            }
            o.Catching = true;
            o.WorkKnown = false;
            var full = new SKSizeI(o.Width, o.Height);
            if (usable.Width >= full.Width && usable.Height >= full.Height)
            {
                FoundWork(o, new SKPointI(0, 0));
            }
            else if (o.Remembered is { } r && r.Full == full && r.Usable == usable)
            {
                FoundWork(o, r.Offset);
            }
            else
            {
                Refresh(o);
            }
            AttachBlank(o.Catcher, ref o.CatcherViewport, ref o.CatcherBlank, usable.Width, usable.Height);
            Nudge(o);
        });
        wl.Send(o.Catcher, 6);
    }

    private void StopCatching(Output o)
    {
        EndNudge(o);
        EndProbe(o);
        EndCatcher(o);
        if (o == under)
        {
            under = null;
            touching = false;
            if (buttonsDown > 0)
            {
                buttonsDown = 0;
                Engine.ButtonUp();
            }
            Engine.PointerGone();
        }
    }

    private void EndCatcher(Output o)
    {
        if (o.Catching)
        {
            // Sway 1.9 looks for what is under the mouse while this one is still half there.
            TakeNoInput(o.Catcher);
            wl.Send(o.Catcher, 6);
        }
        Destroy(ref o.CatcherViewport, 0);
        Destroy(ref o.CatcherLayer, 7);
        Destroy(ref o.Catcher, 0);
        Free(ref o.CatcherBlank);
        o.Catching = false;
    }

    /// <summary>The size of the part without panels changed, or where it is.</summary>
    private void Refresh(Output o)
    {
        o.Info = null;
        if (o == drawnOn)
        {
            Use(o);
        }
    }

    // A layer surface that keeps clear of panels is told its size but not where it is. So the first time,
    // another invisible one that covers the whole screen takes its place for a moment: the pointer leaves
    // the one and enters the other at the same spot, and both report it in their own coordinates.
    // (Never both at once: which of two would be on top differs between compositors.)

    private void StartProbe(Output o)
    {
        EndCatcher(o);
        under = null;
        (o.Probe, o.ProbeLayer) = MakeLayer(o, -1, (_, _) => { }, (op, a) =>
        {
            if (op == 1)
            {
                EndProbe(o);
                return;
            }
            uint serial = a.U();
            int w = a.I(), h = a.I();
            wl.Send(o.ProbeLayer, 6, serial);
            // Sway repeats this to every surface when any of them changes, also when Nudge's does.
            if (o.ProbeBlank == null)
            {
                AttachBlank(o.Probe, ref o.ProbeViewport, ref o.ProbeBlank, w, h);
                Nudge(o);
            }
        });
        wl.Send(o.Probe, 6);
    }

    // Sway 1.12 and KWin 6 look for what is under a resting mouse just before a new surface can be found
    // there, so it would stay with the app underneath until it moves. They look again when another surface
    // comes and goes: this one, which shows nothing and takes no input.

    private void Nudge(Output o)
    {
        EndNudge(o);
        (o.Nudger, o.NudgerLayer) = MakeLayer(o, -1, (_, _) => { }, (op, a) =>
        {
            if (op == 0)
            {
                uint serial = a.U();
                int w = a.I(), h = a.I();
                wl.Send(o.NudgerLayer, 6, serial);
                AttachBlank(o.Nudger, ref o.NudgerViewport, ref o.NudgerBlank, w, h);
            }
            EndNudge(o);
        });
        TakeNoInput(o.Nudger);
        wl.Send(o.Nudger, 6);
    }

    private void EndNudge(Output o)
    {
        Destroy(ref o.NudgerViewport, 0);
        Destroy(ref o.NudgerLayer, 7);
        Destroy(ref o.Nudger, 0);
        Free(ref o.NudgerBlank);
    }

    private void EndProbe(Output o)
    {
        Destroy(ref o.ProbeViewport, 0);
        Destroy(ref o.ProbeLayer, 7);
        Destroy(ref o.Probe, 0);
        Free(ref o.ProbeBlank);
    }

    private void OnProbeEnter(Output o, Vector2 at)
    {
        int gapX = o.Width - o.Usable.Width, gapY = o.Height - o.Usable.Height;
        var d = at - o.CatcherPoint;
        // Panels usually sit on one side, so the answer is nearly always 0 or the whole gap. Anything
        // else more likely means that the mouse moved in between: look again.
        static int? Snap(float v, int gap) => Math.Abs(v) < 3 ? 0 : Math.Abs(v - gap) < 3 ? gap : null;
        int? x = gapX == 0 ? 0 : Snap(d.X, gapX), y = gapY == 0 ? 0 : Snap(d.Y, gapY);
        if ((x == null || y == null) && ++o.ProbeTries < 6)
        {
            StartCatching(o);
            return;
        }
        FoundWork(o, new SKPointI(
            x ?? Math.Clamp((int)Math.Round(d.X), 0, gapX),
            y ?? Math.Clamp((int)Math.Round(d.Y), 0, gapY)));
        StartCatching(o);
    }

    private void FoundWork(Output o, SKPointI offset)
    {
        var full = new SKSizeI(o.Width, o.Height);
        if (o.Remembered != (full, o.Usable, offset))
        {
            Log.Write($"{o.Name}: panels leave {o.Usable.Width}x{o.Usable.Height}+{offset.X}+{offset.Y}");
        }
        o.Remembered = (full, o.Usable, offset);
        o.Work = SKRectI.Create(offset, o.Usable);
        o.WorkKnown = true;
        Refresh(o);
    }

    public override void Upkeep(double now)
    {
        if (frameWaiting && now - frameAsked > 1)
        {
            frameWaiting = false; // e.g. the screen was off
        }
    }

    // ---- Which output ------------------------------------------------------------------------

    private ScreenInfo InfoOf(Output o)
    {
        if (o.Info == null)
        {
            int w = (int)Math.Round(o.Width * o.Scale), h = (int)Math.Round(o.Height * o.Scale);
            // Until the panels are found, stay above where one could be.
            int bottom = o.WorkKnown ? o.Work.Bottom : o.Usable.Height > 0 ? o.Usable.Height : o.Height;
            o.Info = new ScreenInfo(o.Global, 0, 0, w, h, (int)Math.Round(bottom * o.Scale), (float)o.Scale, o.Hz);
        }
        return o.Info;
    }

    private void Use(Output o)
    {
        if (drawnOn != null && drawnOn != o)
        {
            FreeBuffers(drawnOn);
            ShowBlank(drawnOn);
            frameWaiting = false;
        }
        drawnOn = o;
        Engine.ScreenChanged(InfoOf(o));
    }

    /// <summary>The mouse is at this spot of the output's catcher.</summary>
    private void MoveOn(Output o, Vector2 at)
    {
        o.CatcherPoint = at;
        if (o.WorkKnown)
        {
            PointAt(o, at + new Vector2(o.Work.Left, o.Work.Top));
        }
        else
        {
            StartProbe(o);
        }
    }

    private void PointAt(Output o, Vector2 at)
    {
        if (drawnOn != o)
        {
            Use(o);
        }
        Engine.PointerAt(InfoOf(o), new Vector2((float)(at.X * o.Scale), (float)(at.Y * o.Scale)));
    }

    // ---- Input -------------------------------------------------------------------------------

    private void OnPointer(int op, WlReader a)
    {
        switch (op)
        {
            case 0: // enter
                enterSerial = a.U();
                uint surface = a.U();
                var at = new Vector2((float)a.F(), (float)a.F());
                wl.Send(pointerObject, 0, enterSerial, 0, 0, 0); // no cursor
                if (outputs.FirstOrDefault(o => o.Probe == surface && surface != 0) is { } probed)
                {
                    PointAt(probed, at);
                    OnProbeEnter(probed, at);
                }
                else if (outputs.FirstOrDefault(o => o.Catcher == surface && surface != 0) is { } entered)
                {
                    under = entered;
                    MoveOn(entered, at);
                }
                break;
            case 1: // leave
                a.U();
                if (under is { WorkKnown: true } && under.Catcher == a.U())
                {
                    under = null;
                    if (buttonsDown > 0)
                    {
                        buttonsDown = 0;
                        Engine.ButtonUp();
                    }
                    Engine.PointerGone();
                }
                break;
            case 2: // motion
                a.U();
                if (under != null)
                {
                    MoveOn(under, new Vector2((float)a.F(), (float)a.F()));
                }
                break;
            case 3: // button
                a.U();
                a.U();
                a.U();
                bool down = a.U() == 1;
                if (under == null)
                {
                    break;
                }
                if (down && buttonsDown++ == 0)
                {
                    Engine.ButtonDown();
                }
                else if (!down && buttonsDown > 0 && --buttonsDown == 0)
                {
                    Engine.ButtonUp();
                }
                break;
        }
    }

    private int touchId;

    private void OnTouch(int op, WlReader a)
    {
        switch (op)
        {
            case 0: // down
                a.U();
                a.U();
                uint surface = a.U();
                int id = a.I();
                if (!touching && outputs.FirstOrDefault(o => o.Catcher == surface && surface != 0) is { } o)
                {
                    touching = true;
                    touchId = id;
                    under = o;
                    MoveOn(o, new Vector2((float)a.F(), (float)a.F()));
                    Engine.ButtonDown();
                }
                break;
            case 1: // up
                a.U();
                a.U();
                if (touching && a.I() == touchId)
                {
                    touching = false;
                    Engine.ButtonUp();
                }
                break;
            case 2: // motion
                a.U();
                if (touching && a.I() == touchId && under != null)
                {
                    MoveOn(under, new Vector2((float)a.F(), (float)a.F()));
                }
                break;
            case 4: // cancel
                if (touching)
                {
                    touching = false;
                    Engine.ButtonUp();
                }
                break;
        }
    }

    private uint modifiers;
    private bool hasKeyboard;

    private void OnKeyboard(int op, WlReader a)
    {
        switch (op)
        {
            case 0:
                a.U();
                xkb.Load(a.Fd(), a.U());
                break;
            case 1:
                hasKeyboard = true;
                break;
            case 2:
                hasKeyboard = false;
                modifiers = 0;
                if (!KeyboardHandledElsewhere && !SeesModifiers)
                {
                    Engine.SetInteracting(false);
                }
                break;
            case 3:
                a.U();
                a.U();
                uint code = a.U();
                if (a.U() == 1 && hasKeyboard)
                {
                    OnKey(xkb.Keysym(code));
                }
                break;
            case 4:
                a.U();
                modifiers = a.U();
                // Some compositors also send this without the keyboard, and then don't say when the key is let go.
                if (!KeyboardHandledElsewhere && !SeesModifiers && hasKeyboard)
                {
                    uint key = Preferences.InteractKey.Mask();
                    Engine.SetInteracting(key != 0 && (modifiers & key) != 0);
                }
                break;
        }
    }

    private void OnKey(uint sym)
    {
        uint held = modifiers & (1 | 4 | 8 | 64);
        if (sym == Keys.Escape && held == 0)
        {
            Engine.EscapePressed?.Invoke();
            return;
        }
        foreach (var (s, run) in shortcuts)
        {
            if (Keys.Normalize(s.Vk) == Keys.Normalize(sym) && Keys.Mask(s.Modifiers) == held)
            {
                run();
                return;
            }
        }
    }

    // ---- Buffers and frames ------------------------------------------------------------------

    private Buffer Allocate(int w, int h)
    {
        nuint size = (nuint)(w * 4L * h);
        int fd = Libc.memfd_create("tinyhand", 1);
        Libc.ftruncate(fd, (nint)size);
        void* data = Libc.mmap(null, size, 3, 1, fd, 0);
        if ((nint)data == -1)
        {
            throw new OutOfMemoryException("mapping a screen buffer failed");
        }
        var b = new Buffer { Data = (byte*)data, Size = size, Width = w, Height = h, Stale = new Damage(w, h) };
        b.Pool = wl.NewId();
        wl.Send(shmGlobal, 0, b.Pool, WlArg.Fd(fd), (uint)size);
        b.Id = wl.NewId((_, _) => b.Busy = false);
        wl.Send(b.Pool, 0, b.Id, 0, w, h, w * 4, 0 /* premultiplied ARGB */);
        wl.Flush(); // the descriptor has to be sent before it is closed
        Libc.close(fd);
        b.Stale.AddAll();
        return b;
    }

    private void Free(ref Buffer? b)
    {
        if (b == null)
        {
            return;
        }
        wl.Send(b.Id, 0);
        wl.Forget(b.Id);
        wl.Send(b.Pool, 1);
        wl.Forget(b.Pool);
        Libc.munmap(b.Data, b.Size);
        b = null;
    }

    private void FreeBuffers(Output o)
    {
        foreach (var b in o.Buffers)
        {
            var gone = b;
            Free(ref gone!);
        }
        o.Buffers.Clear();
    }

    /// <summary>Something invisible, so the surface exists and gets the mouse. One pixel, stretched when possible.</summary>
    private void AttachBlank(uint surface, ref uint viewport, ref Buffer? blank, int width, int height)
    {
        if (viewporter != 0 && viewport == 0)
        {
            viewport = wl.NewId();
            wl.Send(viewporter, 1, viewport, surface);
        }
        int w = viewport != 0 ? 1 : width, h = viewport != 0 ? 1 : height;
        if (blank == null || blank.Width != w || blank.Height != h)
        {
            Free(ref blank);
            blank = Allocate(w, h);
        }
        wl.Send(surface, 8, 1);
        wl.Send(surface, 1, blank.Id, 0, 0);
        wl.Send(surface, 9, 0, 0, w, h);
        if (viewport != 0)
        {
            wl.Send(viewport, 2, width, height);
        }
        wl.Send(surface, 6);
    }

    private void ShowBlank(Output o)
    {
        if (o.Configured && o.Surface != 0)
        {
            AttachBlank(o.Surface, ref o.Viewport, ref o.Blank, o.Width, o.Height);
        }
    }

    public override void Pump()
    {
        wl.Flush();
        wl.Dispatch();
        wl.Flush();
    }

    public override bool ReadyForFrame(double now) => shown && drawnOn is { Configured: true } && !frameWaiting;

    public override FrameTarget? BeginFrame(Damage damage)
    {
        if (drawnOn is not { Configured: true } o || o.Info is not { } info)
        {
            return null;
        }
        if (o.Buffers.Count > 0 && (o.Buffers[0].Width != info.Width || o.Buffers[0].Height != info.Height))
        {
            FreeBuffers(o);
        }
        current = o.Buffers.FirstOrDefault(b => !b.Busy);
        if (current == null)
        {
            if (o.Buffers.Count >= 3)
            {
                return null;
            }
            current = Allocate(info.Width, info.Height);
            o.Buffers.Add(current);
        }
        foreach (var b in o.Buffers)
        {
            b.Stale.Add(damage);
        }
        return new FrameTarget((IntPtr)current.Data, current.Width * 4, current.Width, current.Height, current.Stale);
    }

    private Buffer? current;

    public override void EndFrame(Damage damage)
    {
        var o = drawnOn!;
        var b = current!;
        wl.Send(o.Surface, 8, o.Viewport != 0 ? 1 : (int)Math.Round(o.Scale));
        wl.Send(o.Surface, 1, b.Id, 0, 0);
        if (o.Viewport != 0)
        {
            wl.Send(o.Viewport, 2, o.Width, o.Height);
        }
        foreach (var r in damage.Rects())
        {
            wl.Send(o.Surface, 9, r.Left, r.Top, r.Width, r.Height);
        }
        wl.Send(o.Surface, 3, wl.NewId((_, _) =>
        {
            if (drawnOn == o)
            {
                frameWaiting = false;
            }
        }));
        wl.Send(o.Surface, 6);
        b.Busy = true;
        frameWaiting = true;
        frameAsked = Engine.Now;
        wl.Flush();
    }

    public override void Dispose() => wl.Dispose();
}
