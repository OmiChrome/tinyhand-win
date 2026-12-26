using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using SkiaSharp;

namespace TinyHand.Overlay;

/// <summary>
/// Runs the overlay on its own thread: follows the pointer, eases the hand, draws ink and toolbar,
/// and decides which clicks are taps. Combines what OverlayRenderer and OverlayController do on
/// Windows, with the same numbers. Drawing is plain memory drawing of only the parts that changed,
/// so it needs no GPU setup, works on any driver, and costs nothing while nothing moves.
/// Public methods are thread safe.
/// </summary>
internal sealed class OverlayEngine : IDisposable
{
    // Same proportions as the macOS ArmView.
    private const double MinRodFrac = 0.05;
    private const double GripLeanFrac = 0.30;
    private const double GripDepthFrac = 0.12;
    private const double GripFollow = 0.08;
    private const double LiftFrac = 0.06;
    private const double ReferenceRate = 120;

    /// <summary>Raised on the overlay thread.</summary>
    public Action? Tapped;
    public Action? EscapePressed;
    public Action? TogglePressed;
    public Action? ClearPressed;
    public Action? ConnectionLost;
    public Toolbar Toolbar { get; } = new();

    private readonly Thread thread;
    private readonly ConcurrentQueue<Action> commands = new();
    private readonly int wakeFd;
    private readonly ManualResetEventSlim started = new();
    private volatile bool quit;
    private Backend? backend;
    private readonly Stopwatch clock = Stopwatch.StartNew();

    // Overlay-thread state
    private bool active;
    private ScreenInfo? screen;
    private Damage damage = new(1, 1);
    private Damage handNow = new(1, 1);
    private Damage handBefore = new(1, 1);
    private readonly Ink ink = new();
    private readonly HandPainter painter = new();
    private PointerStyle style = PointerStyle.Lavender;
    private bool assetLoaded;
    private Vector2 cursor;
    private bool cursorKnown;
    private bool held;
    private bool onToolbar;
    private bool interacting;
    private bool menuOpen;
    private bool normalCursor;
    private double pressAmount;
    private double? gripX;
    private double gripTarget;
    private Vector2? downPoint;
    private double handLenFrac = Preferences.PointerSize;
    private bool showShadow = Preferences.ShowShadow;
    private HandPainter.Pose pose;
    private double[] lastPose = Array.Empty<double>();
    private double lastTick;
    private double lastUpkeep;
    private double revealUntil;
    private bool settling;

    public string BackendName => backend?.Name ?? "none";
    public bool Available => backend != null;
    public bool SeesPointerWhilePassingThrough => backend?.SeesPointerWhilePassingThrough ?? false;
    public bool SeesModifiers => backend?.SeesModifiers ?? false;
    public double Now => clock.Elapsed.TotalSeconds;

    public OverlayEngine(Func<OverlayEngine, Backend?> connect)
    {
        wakeFd = Libc.eventfd(0, 0x80800 /* nonblocking, close on exec */);
        thread = new Thread(() => Run(connect)) { IsBackground = true, Name = "TinyHand overlay", Priority = ThreadPriority.AboveNormal };
        thread.Start();
        started.Wait();
    }

    public unsafe void Wake()
    {
        ulong one = 1;
        Libc.write(wakeFd, &one, 8);
    }

    public void Post(Action action)
    {
        commands.Enqueue(action);
        Wake();
    }

    /// <summary>Run with the backend, if there is one.</summary>
    public void Post(Action<Backend> action) => Post(() =>
    {
        if (backend != null)
        {
            action(backend);
        }
    });

    /// <summary>Run on the overlay thread and wait for the answer.</summary>
    public T Ask<T>(Func<Backend, T> question, T fallback)
    {
        if (backend == null)
        {
            return fallback;
        }
        var answer = new TaskCompletionSource<T>();
        Post(() =>
        {
            try
            {
                answer.TrySetResult(question(backend));
            }
            catch (Exception e)
            {
                Log.Write($"overlay question failed: {e.Message}");
                answer.TrySetResult(fallback);
            }
        });
        return answer.Task.Wait(3000) ? answer.Task.Result : fallback;
    }

    public void SetActive(bool value) => Post(() => SetActiveNow(value));

    public void SetStyle(PointerStyle value) => Post(() =>
    {
        style = value;
        assetLoaded = false;
        UpdateInkColor();
        Toolbar.Select(value);
        lastPose = Array.Empty<double>();
    });

    public void PreferencesChanged() => Post(() =>
    {
        handLenFrac = Preferences.PointerSize;
        showShadow = Preferences.ShowShadow;
        UpdateInkColor();
        Toolbar.Invalidate();
        lastPose = Array.Empty<double>();
    });

    public void SetSoundOn(bool on) => Post(() => Toolbar.SetSoundOn(on));

    public void ClearInk() => Post(() =>
    {
        ink.Clear(damage);
        downPoint = null;
    });

    /// <summary>Our own tray menu is open: let clicks through and show the real cursor.</summary>
    public void SetMenuOpen(bool open) => Post(() =>
    {
        menuOpen = open && active;
        UpdateCursor();
    });

    public void ShowHint(Func<IEnumerable<(string, string)>> parts) => Post(() =>
    {
        Toolbar.ShowHint(parts(), Now + 10);
        revealUntil = Now + 10;
    });

    // ---- Called by the backend ---------------------------------------------------------------

    public bool IsDrawing => ink.IsDrawing;
    public bool IsInteracting => interacting;
    public bool ToolbarContains(Vector2 p) => Toolbar.Contains(p);

    /// <summary>The pointer is at <paramref name="at"/> on this screen.</summary>
    public void PointerAt(ScreenInfo on, Vector2 at)
    {
        if (screen == null || screen.Id != on.Id)
        {
            UseScreen(on);
            revealUntil = Math.Max(revealUntil, Now + 1.5);
        }
        cursor = at;
        cursorKnown = true;
        // Here and not once per frame: on a busy computer a whole line can fit between two frames.
        if (downPoint is { } start)
        {
            float scale = on.Scale;
            if (!ink.IsDrawing && Vector2.Distance(cursor, start) >= 4 * scale)
            {
                ink.Begin(start, (float)Math.Max(3 * scale, on.Height * 0.0055));
            }
            if (ink.IsDrawing)
            {
                ink.Extend(cursor, 1.5f * scale);
            }
        }
    }

    public void PointerGone()
    {
        cursorKnown = false;
        lastPose = Array.Empty<double>();
    }

    /// <summary>Same screen, new size, scale or panels.</summary>
    public void ScreenChanged(ScreenInfo now) => UseScreen(now);

    private void UseScreen(ScreenInfo next)
    {
        bool moved = screen == null || screen.Id != next.Id;
        bool resized = moved || screen!.Width != next.Width || screen.Height != next.Height;
        screen = next;
        if (moved)
        {
            Release();
            gripX = null;
        }
        if (resized)
        {
            damage = new Damage(next.Width, next.Height);
            handNow = new Damage(next.Width, next.Height);
            handBefore = new Damage(next.Width, next.Height);
            ink.Clear(null);
            lastPose = Array.Empty<double>();
        }
        damage.AddAll();
        Toolbar.PlaceOn(next.Width, next.Height, next.WorkBottom, next.Scale);
        Log.Write($"screen {next.Describe} work bottom {next.WorkBottom}");
    }

    public void ButtonDown()
    {
        if (!cursorKnown)
        {
            return;
        }
        if (Toolbar.Contains(cursor))
        {
            onToolbar = true;
            Toolbar.Press(cursor);
            return;
        }
        pressAmount = 1;
        held = true;
        downPoint = cursor;
        Toolbar.HideHint();
        Tapped?.Invoke();
    }

    public void ButtonUp()
    {
        if (onToolbar)
        {
            onToolbar = false;
            Toolbar.ReleaseAt(cursor);
            return;
        }
        Release();
    }

    /// <summary>A real click with the interact key held: the hand dips but never draws.</summary>
    public void InteractPress(bool down)
    {
        if (down)
        {
            pressAmount = 1;
        }
        held = down;
    }

    /// <summary>The interact key went down or up.</summary>
    public void SetInteracting(bool on)
    {
        if (interacting == on || (on && (!active || ink.IsDrawing || held)))
        {
            return;
        }
        interacting = on;
        UpdateCursor();
    }

    // ---- Overlay thread ----------------------------------------------------------------------

    private void Run(Func<OverlayEngine, Backend?> connect)
    {
        try
        {
            backend = connect(this);
        }
        catch (Exception e)
        {
            Log.Write($"overlay failed to start: {e}");
        }
        started.Set();
        while (!quit)
        {
            double wait = -1;
            try
            {
                DrainWake();
                backend?.Pump();
                while (commands.TryDequeue(out var command))
                {
                    command();
                }
                if (backend is { Broken: true })
                {
                    Log.Write("lost the connection to the display server");
                    ConnectionLost?.Invoke();
                    backend = null;
                    active = false;
                }
                if (active && backend != null)
                {
                    wait = Step();
                }
                backend?.Pump();
            }
            catch (Exception e)
            {
                Log.Write($"overlay error: {e}");
                wait = 0.1;
            }
            if (commands.IsEmpty)
            {
                WaitForEvents(wait);
            }
        }
        backend?.Dispose();
    }

    private unsafe void DrainWake()
    {
        ulong value;
        Libc.read(wakeFd, &value, 8);
    }

    private unsafe void WaitForEvents(double seconds)
    {
        var fds = stackalloc PollFd[2];
        fds[0] = new PollFd { fd = wakeFd, events = Libc.POLLIN };
        int count = 1;
        if (backend != null)
        {
            fds[1] = new PollFd { fd = backend.FileDescriptor, events = Libc.POLLIN };
            count = 2;
        }
        Libc.poll(fds, (nuint)count, seconds < 0 ? -1 : (int)Math.Ceiling(seconds * 1000));
    }

    /// <summary>Advance and maybe draw one frame. Returns how long it is fine to sleep.</summary>
    private double Step()
    {
        double now = Now;
        if (now - lastUpkeep >= 0.03)
        {
            lastUpkeep = now;
            backend!.Upkeep(now);
            UpdateCursor();
        }
        if (screen == null)
        {
            return 0.03;
        }
        double frame = 1 / Math.Clamp(screen.Hz, 30, 360);
        if (!backend!.ReadyForFrame(now))
        {
            return frame / 4;
        }
        Tick(now);
        if (!damage.IsEmpty)
        {
            Render();
        }
        bool busy = settling || ink.Fading || Toolbar.Animating;
        return busy ? frame / 2 : 0.1;
    }

    private void SetActiveNow(bool value)
    {
        if (value == active || backend == null)
        {
            return;
        }
        active = value;
        if (value)
        {
            gripX = null;
            lastPose = Array.Empty<double>();
            screen = null;
            cursorKnown = false;
            normalCursor = false;
            interacting = false;
            menuOpen = false;
            revealUntil = Now + 3;
            lastTick = Now;
            backend.Show();
            backend.SetPassThrough(false);
            backend.ShowCursor(false);
        }
        else
        {
            Release();
            ink.Clear(null);
            pressAmount = 0;
            onToolbar = interacting = menuOpen = normalCursor = false;
            Toolbar.HideNow();
            backend.ShowCursor(true);
            backend.Hide();
            painter.Dispose();
            assetLoaded = false;
            screen = null;
        }
    }

    private void Release()
    {
        held = false;
        downPoint = null;
        ink.End(Now);
    }

    private void UpdateInkColor() => ink.Color = UI.Icons.ToSkia(Preferences.InkChoice.Resolved(style));

    private void UpdateCursor()
    {
        if (!active || backend == null)
        {
            return;
        }
        bool keep = Preferences.InteractKeepsHand && backend.SeesPointerWhilePassingThrough;
        bool normal = !ink.IsDrawing && !keep && (interacting || menuOpen || backend.OverRealThings);
        backend.SetPassThrough(interacting || menuOpen);
        if (normal != normalCursor)
        {
            normalCursor = normal;
            backend.ShowCursor(normal);
            lastPose = Array.Empty<double>();
        }
    }

    private void EnsureAsset()
    {
        if (assetLoaded)
        {
            return;
        }
        assetLoaded = true;
        painter.Asset = style.AssetName is { } name ? HandAsset.Load(name) : null;
        if (!style.IsLaser && painter.Asset == null)
        {
            Log.Write($"hand {style.Id} unavailable; using the laser dot");
        }
    }

    private void Tick(double now)
    {
        double dt = Math.Clamp(now - lastTick, 0, 0.1);
        lastTick = now;
        EnsureAsset();
        float scale = screen!.Scale;

        ink.Update(now, scale, damage);

        // The toolbar appears when the pointer comes near it.
        var f = Toolbar.Frame;
        float padX = 80 * scale, up = 100 * scale, pad = 10 * scale;
        bool near = cursorKnown && !normalCursor && !f.IsEmpty && cursor.X >= f.Left - padX && cursor.X < f.Right + padX
                    && cursor.Y >= f.Top - up && cursor.Y < f.Bottom + pad;
        Toolbar.SetRevealed(!ink.IsDrawing && (near || now < revealUntil));
        Toolbar.Hover(cursorKnown && !normalCursor && !held ? cursor : null, now);
        Toolbar.Update(now, dt, damage);

        var next = Aim(dt);
        if (!Same(next, lastPose))
        {
            lastPose = next;
            handNow.Clear();
            if (HandVisible)
            {
                if (UseLaser)
                {
                    float r = HandPainter.LaserReach(LaserRadius());
                    handNow.Add(new SKRect(cursor.X - r, cursor.Y - r, cursor.X + r, cursor.Y + r));
                }
                else
                {
                    painter.AddDamage(pose, handNow);
                }
            }
            damage.Add(handBefore);
            damage.Add(handNow);
            (handBefore, handNow) = (handNow, handBefore);
        }
        settling = pressAmount > 0.002 || (HandVisible && !UseLaser && gripX is { } gx && Math.Abs(gripTarget - gx) > 0.5);
    }

    private bool HandVisible => cursorKnown && !normalCursor;
    private bool UseLaser => style.IsLaser || painter.Asset == null;

    private static bool Same(double[] a, double[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }
        for (int i = 0; i < a.Length; i++)
        {
            if (Math.Abs(a[i] - b[i]) > 0.01)
            {
                return false;
            }
        }
        return true;
    }

    /// <summary>The same geometry as macOS ArmView.aim and the Windows renderer, in a y-up frame.</summary>
    private double[] Aim(double dt)
    {
        double w = screen!.Width;
        double h = screen.Height;
        if (!held)
        {
            double decay = 1 - Math.Pow(1 - 0.18, dt * ReferenceRate);
            pressAmount -= pressAmount * decay;
            if (pressAmount < 0.0005)
            {
                pressAmount = 0;
            }
        }
        if (!HandVisible)
        {
            return new double[] { -1 };
        }
        double x = cursor.X, y = h - cursor.Y;

        double follow = 1 - Math.Pow(1 - GripFollow, dt * ReferenceRate);
        double targetX = Math.Min(Math.Max(x + GripLeanFrac * w, w * 0.15), w * 1.05);
        double gx = gripX is { } prev ? prev + (targetX - prev) * follow : targetX;
        gripX = gx;
        gripTarget = targetX;
        double gy = -GripDepthFrac * h;

        if (UseLaser)
        {
            return new[] { 1, LaserRadius(), cursor.X, cursor.Y };
        }
        var a = painter.Asset!;
        double dx = x - gx;
        double dy = y - gy;
        double reach = Math.Sqrt(dx * dx + dy * dy);
        double aimAngle = Math.Atan2(dy, dx);

        double hand = handLenFrac * h * (1 - 0.06 * pressAmount);
        double s = hand / (a.Wrist - a.HandTop);
        double width = s * a.Aspect;
        double handTip = (a.Wrist - a.Tip) * s;
        double tipOffX = (a.TipX - a.RodX) * width;

        double along = Math.Sqrt(Math.Max(0, reach * reach - tipOffX * tipOffX));
        double rodLen = Math.Max(MinRodFrac * h, along - handTip);
        double tipAngle = Math.Atan2(rodLen + handTip, tipOffX);
        double rotation = aimAngle - tipAngle;
        double lift = LiftFrac * h * (1 - 0.8 * pressAmount);
        bool shadow = showShadow && backend!.Translucent;

        pose = new HandPainter.Pose
        {
            Rotation = rotation,
            RodLength = rodLen,
            HandLength = hand,
            Width = width,
            Lift = lift,
            Press = pressAmount,
            Grip = new Vector2((float)gx, (float)(h - gy)),
            Shadow = shadow,
        };
        return new[] { 0, rotation * 100, rodLen, hand, width, gx, lift, pressAmount * 100, shadow ? 1 : 0, a.Aspect * 100 };
    }

    private double LaserRadius() =>
        Math.Max(4 * screen!.Scale, screen.Height * 0.0038 * handLenFrac / 0.13) * (1 + 0.2 * pressAmount);

    // TH_PERF=1 logs how long frames take.
    private static readonly bool Perf = Environment.GetEnvironmentVariable("TH_PERF") == "1";
    private int perfFrames;
    private double perfMs, perfWorst, perfSince;

    private void Render()
    {
        if (backend!.BeginFrame(damage) is not { } target)
        {
            return; // No free buffer yet; the damage stays for the next try.
        }
        double t0 = Now;
        if (HandVisible && !UseLaser)
        {
            painter.Prepare(pose, handLenFrac * screen!.Height, LiftFrac * screen.Height);
        }
        var info = new SKImageInfo(target.Width, target.Height, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var surface = SKSurface.Create(info, target.Pixels, target.Stride))
        {
            var canvas = surface.Canvas;
            foreach (var r in target.Stale.Rects())
            {
                var clip = new SKRect(r.Left, r.Top, r.Right, r.Bottom);
                canvas.Save();
                canvas.ClipRect(clip, SKClipOperation.Intersect, false);
                canvas.Clear();
                ink.Draw(canvas, clip, screen!.Scale);
                Toolbar.Draw(canvas, clip);
                if (HandVisible)
                {
                    if (UseLaser)
                    {
                        HandPainter.DrawLaser(canvas, cursor, LaserRadius(), pressAmount, backend.Translucent);
                    }
                    else
                    {
                        painter.DrawShadow(canvas, pose);
                        painter.DrawHand(canvas, pose);
                    }
                }
                canvas.Restore();
            }
            canvas.Flush();
        }
        target.Stale.Clear();
        backend.EndFrame(damage);
        damage.Clear();
        if (Perf)
        {
            double ms = (Now - t0) * 1000;
            perfFrames++;
            perfMs += ms;
            perfWorst = Math.Max(perfWorst, ms);
            if (Now - perfSince >= 1)
            {
                Log.Write($"perf: frames={perfFrames} draw+present={perfMs / perfFrames:F2}ms worst={perfWorst:F2}ms " +
                          $"cpu={Process.GetCurrentProcess().TotalProcessorTime.TotalMilliseconds:F0}ms total");
                perfFrames = 0;
                perfMs = perfWorst = 0;
                perfSince = Now;
            }
        }
    }

    public void Dispose()
    {
        quit = true;
        Wake();
        thread.Join(1000);
    }
}
