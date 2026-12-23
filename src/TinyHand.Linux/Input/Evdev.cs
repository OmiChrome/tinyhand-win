using TinyHand.Overlay;

namespace TinyHand.Input;

/// <summary>
/// Watches the keyboards directly, like an X11 grab would, when the user is allowed to read them (a
/// member of the "input" group). Fills in what the desktop can't provide, such as "Alt is held",
/// without taking the keyboard from the app. It only compares keys with the shortcuts; nothing is
/// stored. TinyHand never asks for this permission.
/// </summary>
internal sealed unsafe class Evdev : IDisposable
{
    private readonly OverlayEngine engine;
    private readonly bool shortcuts, escape;
    private readonly Dictionary<string, int> keyboards;
    private readonly int stopFd = Libc.eventfd(0, 0x80800);
    private volatile bool stop;
    private volatile bool active;
    private Shortcut? toggle, clear;

    // Overlay thread
    private readonly HashSet<uint> down = new();

    private Evdev(OverlayEngine engine, bool shortcuts, bool escape, Dictionary<string, int> keyboards)
    {
        (this.engine, this.shortcuts, this.escape, this.keyboards) = (engine, shortcuts, escape, keyboards);
        new Thread(Watch) { IsBackground = true, Name = "TinyHand keyboards" }.Start();
    }

    public static Evdev? TryOpen(OverlayEngine engine, bool shortcuts, bool escape)
    {
        var found = new Dictionary<string, int>();
        Scan(found);
        return found.Count == 0 ? null : new Evdev(engine, shortcuts, escape, found);
    }

    private static void Scan(Dictionary<string, int> known)
    {
        if (!Directory.Exists("/dev/input"))
        {
            return;
        }
        const int size = 96;
        var keys = stackalloc byte[size];
        foreach (var path in Directory.GetFiles("/dev/input", "event*").Where(p => !known.ContainsKey(p)))
        {
            int fd = Libc.open(path, 0x80800 /* read only, nonblocking, close on exec */);
            if (fd < 0)
            {
                continue;
            }
            new Span<byte>(keys, size).Clear();
            Libc.ioctl(fd, (nuint)(2u << 30 | size << 16 | 'E' << 8 | 0x21) /* EVIOCGBIT(EV_KEY) */, keys);
            static bool Can(byte* bits, int key) => (bits[key / 8] >> (key % 8) & 1) != 0;
            if (Can(keys, 30) && Can(keys, 56) && Can(keys, 1)) // A, Alt and Esc: a keyboard
            {
                known[path] = fd;
            }
            else
            {
                Libc.close(fd);
            }
        }
    }

    public void Bind(Shortcut toggle, Shortcut clear) => (this.toggle, this.clear) = (toggle, clear);

    public void Unbind() => toggle = clear = null;

    public void SetActive(bool on) => active = on;

    private void Watch()
    {
        const int size = 24;
        const int most = 64;
        var buffer = stackalloc byte[size * 32];
        var fds = stackalloc PollFd[most + 1];
        while (!stop)
        {
            var list = keyboards.ToArray();
            int count = Math.Min(list.Length, most);
            fds[0] = new PollFd { fd = stopFd, events = Libc.POLLIN };
            for (int i = 0; i < count; i++)
            {
                fds[i + 1] = new PollFd { fd = list[i].Value, events = Libc.POLLIN };
            }
            if (Libc.poll(fds, (nuint)(count + 1), 5000) == 0)
            {
                Scan(keyboards); // a keyboard may have been plugged in
                continue;
            }
            for (int i = 0; i < count; i++)
            {
                if (fds[i + 1].revents == 0)
                {
                    continue;
                }
                nint n = Libc.read(list[i].Value, buffer, size * 32);
                if (n <= 0)
                {
                    if ((fds[i + 1].revents & ~Libc.POLLIN) != 0)
                    {
                        Libc.close(list[i].Value);
                        keyboards.Remove(list[i].Key);
                    }
                    continue;
                }
                for (nint at = 0; at + size <= n; at += size)
                {
                    ushort type = *(ushort*)(buffer + at + 16), code = *(ushort*)(buffer + at + 18);
                    int value = *(int*)(buffer + at + 20);
                    if (type == 1 && value != 2)
                    {
                        engine.Post(b => OnKey(b.Keysym(code), value == 1));
                    }
                }
            }
        }
        foreach (var fd in keyboards.Values)
        {
            Libc.close(fd);
        }
    }

    private void OnKey(uint sym, bool pressed)
    {
        if (!pressed)
        {
            down.Remove(sym);
        }
        else
        {
            down.Add(sym);
        }
        uint mods = 0;
        foreach (var key in down)
        {
            mods |= key switch
            {
                Keys.ShiftL or Keys.ShiftR => Win32.MOD_SHIFT,
                Keys.ControlL or Keys.ControlR => Win32.MOD_CONTROL,
                Keys.AltL or Keys.AltR => Win32.MOD_ALT,
                Keys.SuperL or Keys.SuperR => Win32.MOD_WIN,
                _ => 0,
            };
        }
        if (active && Preferences.InteractKey.Matches(sym))
        {
            engine.SetInteracting(pressed);
        }
        if (!pressed)
        {
            return;
        }
        if (sym == Keys.Escape && mods == 0 && active && escape)
        {
            engine.EscapePressed?.Invoke();
        }
        if (!shortcuts)
        {
            return;
        }
        if (toggle is { } t && Keys.Normalize(t.Vk) == Keys.Normalize(sym) && t.Modifiers == mods)
        {
            engine.TogglePressed?.Invoke();
        }
        if (clear is { } c && Keys.Normalize(c.Vk) == Keys.Normalize(sym) && c.Modifiers == mods)
        {
            engine.ClearPressed?.Invoke();
        }
    }

    public void Dispose()
    {
        stop = true;
        ulong one = 1;
        Libc.write(stopFd, &one, 8);
    }
}
