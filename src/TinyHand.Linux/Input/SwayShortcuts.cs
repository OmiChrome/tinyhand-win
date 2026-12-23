using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using TinyHand.Overlay;

namespace TinyHand.Input;

/// <summary>
/// Sway: bindings added at run time over its IPC socket. They run "nop tinyhand ...", which does
/// nothing by itself, and Sway reports every binding it runs, so there is no program to launch and
/// nothing is left behind that could misfire. Sway forgets them on "reload"; they are added again.
/// </summary>
internal sealed class SwayShortcuts : ShortcutSource
{
    private readonly OverlayEngine engine;
    private readonly Socket commands;
    private readonly Socket events;
    private readonly object gate = new();
    private readonly List<string> bound = new();     // shortcuts
    private readonly List<string> activeBound = new(); // Esc and the interact key

    public override string Name => "sway";
    public override bool HasEscape => true;
    public override bool HasInteract => true;

    public static ShortcutSource? TryOpen(OverlayEngine engine) =>
        Environment.GetEnvironmentVariable("SWAYSOCK") is { Length: > 0 } path && File.Exists(path) ? new SwayShortcuts(engine, path) : null;

    private SwayShortcuts(OverlayEngine engine, string path)
    {
        this.engine = engine;
        commands = Connect(path);
        events = Connect(path);
        Request(events, 2, """["binding","workspace"]""");
        new Thread(Listen) { IsBackground = true, Name = "TinyHand sway" }.Start();
    }

    private static Socket Connect(string path)
    {
        var s = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        s.Connect(new UnixDomainSocketEndPoint(path));
        return s;
    }

    private static string Request(Socket socket, int type, string payload)
    {
        var body = Encoding.UTF8.GetBytes(payload);
        var message = new byte[14 + body.Length];
        "i3-ipc"u8.CopyTo(message);
        BitConverter.TryWriteBytes(message.AsSpan(6), body.Length);
        BitConverter.TryWriteBytes(message.AsSpan(10), type);
        body.CopyTo(message, 14);
        socket.Send(message);
        return Read(socket).Payload;
    }

    private static (int Type, string Payload) Read(Socket socket)
    {
        var header = new byte[14];
        Fill(socket, header);
        var body = new byte[BitConverter.ToInt32(header, 6)];
        Fill(socket, body);
        return (BitConverter.ToInt32(header, 10), Encoding.UTF8.GetString(body));
    }

    private static void Fill(Socket socket, byte[] into)
    {
        for (int at = 0; at < into.Length;)
        {
            int n = socket.Receive(into, at, into.Length - at, SocketFlags.None);
            if (n <= 0)
            {
                throw new EndOfStreamException("sway closed the connection");
            }
            at += n;
        }
    }

    private void Listen()
    {
        try
        {
            while (true)
            {
                var (type, payload) = Read(events);
                using var json = JsonDocument.Parse(payload);
                var change = json.RootElement.TryGetProperty("change", out var c) ? c.GetString() : null;
                if (type == unchecked((int)0x80000000) && change == "reload")
                {
                    Restore();
                }
                else if (type == unchecked((int)0x80000005) && json.RootElement.TryGetProperty("binding", out var binding))
                {
                    Run(binding.GetProperty("command").GetString());
                }
            }
        }
        catch (Exception e)
        {
            Log.Write($"sway events ended: {e.Message}");
        }
    }

    private void Run(string? command)
    {
        switch (command)
        {
            case "nop tinyhand toggle":
                engine.TogglePressed?.Invoke();
                break;
            case "nop tinyhand clear":
                engine.ClearPressed?.Invoke();
                break;
            case "nop tinyhand escape":
                engine.EscapePressed?.Invoke();
                break;
            case "nop tinyhand interact-down":
                engine.Post(() => engine.SetInteracting(true));
                break;
            case "nop tinyhand interact-up":
                engine.Post(() => engine.SetInteracting(false));
                break;
        }
    }

    private static string Combo(Shortcut s)
    {
        var parts = new List<string>();
        if ((s.Modifiers & Win32.MOD_CONTROL) != 0) parts.Add("Ctrl");
        if ((s.Modifiers & Win32.MOD_ALT) != 0) parts.Add("Mod1");
        if ((s.Modifiers & Win32.MOD_SHIFT) != 0) parts.Add("Shift");
        if ((s.Modifiers & Win32.MOD_WIN) != 0) parts.Add("Mod4");
        parts.Add(Keys.Name(s.Vk));
        return string.Join('+', parts);
    }

    private bool Add(List<string> list, string keys, string action)
    {
        if (!Request(commands, 0, $"bindsym --no-warn {keys} nop tinyhand {action}").Contains("true"))
        {
            return false;
        }
        list.Add($"{keys} nop tinyhand {action}");
        return true;
    }

    private void Remove(List<string> list)
    {
        foreach (var binding in list)
        {
            Request(commands, 0, $"unbindsym {binding[..binding.IndexOf(" nop", StringComparison.Ordinal)]}");
        }
        list.Clear();
    }

    private void Restore()
    {
        lock (gate)
        {
            foreach (var binding in bound.Concat(activeBound))
            {
                Request(commands, 0, $"bindsym --no-warn {binding}");
            }
        }
    }

    public override bool Bind(Shortcut toggle, Shortcut clear)
    {
        lock (gate)
        {
            Remove(bound);
            return Add(bound, Combo(toggle), "toggle") & Add(bound, Combo(clear), "clear");
        }
    }

    public override void Unbind()
    {
        lock (gate)
        {
            Remove(bound);
        }
    }

    public override void SetActive(bool active)
    {
        lock (gate)
        {
            Remove(activeBound);
            if (!active)
            {
                return;
            }
            Add(activeBound, "Escape", "escape");
            var names = Preferences.InteractKey switch
            {
                InteractKey.Alt => new[] { "Alt_L", "Alt_R" },
                InteractKey.Ctrl => new[] { "Control_L", "Control_R" },
                InteractKey.Shift => new[] { "Shift_L", "Shift_R" },
                _ => Array.Empty<string>(),
            };
            foreach (var name in names)
            {
                Add(activeBound, $"--no-repeat {name}", "interact-down");
                Add(activeBound, $"--release {name}", "interact-up");
            }
        }
    }

    public override void Dispose()
    {
        commands.Dispose();
        events.Dispose();
    }
}
