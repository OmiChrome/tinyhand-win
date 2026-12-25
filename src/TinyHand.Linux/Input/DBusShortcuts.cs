using TinyHand.Overlay;
using Tmds.DBus.Protocol;

namespace TinyHand.Input;

internal static class Bus
{
    public static T Wait<T>(Func<Task<T>> work, int milliseconds = 3000)
    {
        var task = Task.Run(work);
        return task.Wait(milliseconds) ? task.Result : throw new TimeoutException("no answer on D-Bus");
    }

    public static DBusConnection Connect()
    {
        var address = DBusAddress.Session ?? throw new InvalidOperationException("no session bus");
        var bus = new DBusConnection(address);
        Wait(async () =>
        {
            await bus.ConnectAsync();
            return true;
        });
        return bus;
    }
}

/// <summary>
/// KDE Plasma: the same service KDE's own apps register their shortcuts with, so they also show up in
/// System Settings. Esc is registered only while the pointer is on. The interact key
/// isn't a shortcut, so the overlay asks KWin for it; where KWin is too old, it takes the keyboard to see it.
/// </summary>
internal sealed class KdeShortcuts : ShortcutSource
{
    private const string Service = "org.kde.kglobalaccel", Root = "/kglobalaccel", Interface = "org.kde.KGlobalAccel";
    private readonly DBusConnection bus;

    public override string Name => "kde";
    public override bool HasEscape => true;

    public static ShortcutSource? TryOpen(OverlayEngine engine)
    {
        if (!(Environment.GetEnvironmentVariable("XDG_CURRENT_DESKTOP") ?? "").Contains("KDE", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }
        return new KdeShortcuts(engine, Bus.Connect());
    }

    private KdeShortcuts(OverlayEngine engine, DBusConnection bus)
    {
        this.bus = bus;
        foreach (var (id, _) in Actions)
        {
            Call("doRegister", "as", ActionId(id));
        }
        Bus.Wait(async () => await bus.WatchSignalAsync(Service, "/component/tinyhand", "org.kde.kglobalaccel.Component", "globalShortcutPressed",
            static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                r.ReadString();
                return r.ReadString();
            },
            n =>
            {
                switch (n.HasValue ? n.Value : null)
                {
                    case "toggle":
                        engine.TogglePressed?.Invoke();
                        break;
                    case "clear":
                        engine.ClearPressed?.Invoke();
                        break;
                    case "escape":
                        engine.EscapePressed?.Invoke();
                        break;
                }
            }, ObserverFlags.None, false, null));
    }

    private static readonly (string Id, string Title)[] Actions =
    {
        ("toggle", "Turn the pointer on or off"), ("clear", "Clear the drawing"), ("escape", "Put the pointer away"),
    };

    private static string[] ActionId(string id) => new[] { "tinyhand", id, "TinyHand", Actions.First(a => a.Id == id).Title };

    private void Call(string member, string signature, string[] action) => Bus.Wait(async () =>
    {
        MessageBuffer Message()
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(destination: Service, path: Root, @interface: Interface, member: member, signature: signature);
            w.WriteArray(action);
            return w.CreateMessage();
        }
        await bus.CallMethodAsync(Message());
        return true;
    });

    /// <summary>Returns false when Plasma has given the keys to something else.</summary>
    private bool Set(string id, int key) => Bus.Wait(async () =>
    {
        MessageBuffer Message()
        {
            using var w = bus.GetMessageWriter();
            w.WriteMethodCallHeader(destination: Service, path: Root, @interface: Interface, member: "setShortcut", signature: "asaiu");
            w.WriteArray(ActionId(id));
            w.WriteArray(key == 0 ? Array.Empty<int>() : new[] { key });
            w.WriteUInt32(2 | 4); // active, and use exactly this instead of what was saved
            return w.CreateMessage();
        }
        var given = await bus.CallMethodAsync(Message(), static (Message m, object? _) => m.GetBodyReader().ReadArrayOfInt32(), null);
        return key == 0 || given.Contains(key);
    });

    private static int QtKey(Shortcut s)
    {
        uint sym = Keys.Normalize(s.Vk);
        int key = sym switch
        {
            >= 'a' and <= 'z' => (int)sym - 32,
            < 0x80 => (int)sym,
            >= Keys.F1 and < Keys.F1 + 24 => 0x01000030 + (int)(sym - Keys.F1),
            Keys.Escape => 0x01000000,
            0xFF09 => 0x01000001, // Tab
            0xFF08 => 0x01000003, // Backspace
            0xFF0D => 0x01000004, // Return
            0xFF63 => 0x01000006, // Insert
            0xFFFF => 0x01000007, // Delete
            0xFF13 => 0x01000008, // Pause
            0xFF61 => 0x01000009, // Print
            0xFF50 => 0x01000010, // Home
            0xFF57 => 0x01000011, // End
            >= 0xFF51 and <= 0xFF54 => 0x01000012 + (int)(sym - 0xFF51), // arrows
            0xFF55 => 0x01000016, // Page Up
            0xFF56 => 0x01000017, // Page Down
            0xFF67 => 0x01000055, // Menu
            _ => 0,
        };
        if (key == 0)
        {
            return 0;
        }
        if ((s.Modifiers & Win32.MOD_SHIFT) != 0) key |= 0x02000000;
        if ((s.Modifiers & Win32.MOD_CONTROL) != 0) key |= 0x04000000;
        if ((s.Modifiers & Win32.MOD_ALT) != 0) key |= 0x08000000;
        if ((s.Modifiers & Win32.MOD_WIN) != 0) key |= 0x10000000;
        return key;
    }

    public override bool Bind(Shortcut toggle, Shortcut clear) => Set("toggle", QtKey(toggle)) & Set("clear", QtKey(clear));

    public override void Unbind()
    {
        Call("setInactive", "as", ActionId("toggle"));
        Call("setInactive", "as", ActionId("clear"));
    }

    public override void SetActive(bool active)
    {
        if (active)
        {
            Set("escape", 0x01000000);
        }
        else
        {
            Set("escape", 0);
            Call("setInactive", "as", ActionId("escape"));
        }
    }

    public override void Dispose() => bus.Dispose();
}

/// <summary>
/// GNOME 48 and others: the desktop portal's global shortcuts. The desktop asks the user once and may
/// let them pick other keys, so it is the desktop's settings that count.
/// </summary>
internal sealed class PortalShortcuts : ShortcutSource
{
    private const string Service = "org.freedesktop.portal.Desktop", Root = "/org/freedesktop/portal/desktop";
    private const string Interface = "org.freedesktop.portal.GlobalShortcuts";
    private readonly DBusConnection bus;
    private readonly string session;
    private int requests;
    private bool paused;
    private bool bound;

    public override string Name => "portal";

    public static ShortcutSource? TryOpen(OverlayEngine engine)
    {
        var bus = Bus.Connect();
        try
        {
            uint version = Bus.Wait(async () =>
            {
                MessageBuffer Message()
                {
                    using var w = bus.GetMessageWriter();
                    w.WriteMethodCallHeader(destination: Service, path: Root, @interface: "org.freedesktop.DBus.Properties", member: "Get", signature: "ss");
                    w.WriteString(Interface);
                    w.WriteString("version");
                    return w.CreateMessage();
                }
                return await bus.CallMethodAsync(Message(), static (Message m, object? _) => m.GetBodyReader().ReadVariantValue().GetUInt32(), null);
            });
            return version > 0 ? new PortalShortcuts(engine, bus) : null;
        }
        catch
        {
            bus.Dispose();
            throw;
        }
    }

    private PortalShortcuts(OverlayEngine engine, DBusConnection bus)
    {
        this.bus = bus;
        try
        {
            // Newer portals want to know who is asking; older ones don't have this.
            Bus.Wait(async () =>
            {
                MessageBuffer Message()
                {
                    using var w = bus.GetMessageWriter();
                    w.WriteMethodCallHeader(destination: Service, path: Root, @interface: "org.freedesktop.host.portal.Registry", member: "Register", signature: "sa{sv}");
                    w.WriteString("tinyhand");
                    w.WriteDictionary(new Dictionary<string, VariantValue>());
                    return w.CreateMessage();
                }
                await bus.CallMethodAsync(Message());
                return true;
            });
        }
        catch (Exception e)
        {
            Log.Write($"portal registration: {e.InnerException?.Message ?? e.Message}");
        }
        var results = Request("CreateSession", "a{sv}", (ref MessageWriter w, Dictionary<string, VariantValue> options) =>
        {
            options["session_handle_token"] = "tinyhand";
            w.WriteDictionary(options);
        }, 5000);
        session = results["session_handle"].GetString();
        Bus.Wait(async () => await bus.WatchSignalAsync(Service, Root, Interface, "Activated",
            static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadObjectPathAsString(), r.ReadString());
            },
            n =>
            {
                if (!n.HasValue || paused || n.Value.Item1 != session)
                {
                    return;
                }
                var id = n.Value.Item2;
                if (id == "toggle")
                {
                    engine.TogglePressed?.Invoke();
                }
                else if (id == "clear")
                {
                    engine.ClearPressed?.Invoke();
                }
            }, ObserverFlags.None, false, null));
    }

    private delegate void Body(ref MessageWriter writer, Dictionary<string, VariantValue> options);

    /// <summary>Portal calls answer later, with a signal on a path made from the sender's name and a token.</summary>
    private Dictionary<string, VariantValue> Request(string member, string signature, Body body, int timeout) => Bus.Wait(async () =>
    {
        var token = $"tinyhand{++requests}";
        var path = $"{Root}/request/{bus.UniqueName!.TrimStart(':').Replace('.', '_')}/{token}";
        var done = new TaskCompletionSource<(uint Code, Dictionary<string, VariantValue> Results)>();
        using var watch = await bus.WatchSignalAsync(Service, path, "org.freedesktop.portal.Request", "Response",
            static (Message m, object? _) =>
            {
                var r = m.GetBodyReader();
                return (r.ReadUInt32(), r.ReadDictionaryOfStringToVariantValue());
            },
            n =>
            {
                if (n.HasValue)
                {
                    done.TrySetResult(n.Value);
                }
            }, ObserverFlags.None, false, null);
        MessageBuffer Message()
        {
            var w = bus.GetMessageWriter();
            try
            {
                w.WriteMethodCallHeader(destination: Service, path: Root, @interface: Interface, member: member, signature: signature);
                body(ref w, new Dictionary<string, VariantValue> { ["handle_token"] = token });
                return w.CreateMessage();
            }
            finally
            {
                w.Dispose();
            }
        }
        await bus.CallMethodAsync(Message());
        var (code, results) = await done.Task;
        return code == 0 ? results : throw new InvalidOperationException($"the desktop declined {member} ({code})");
    }, timeout);

    private static string Trigger(Shortcut s)
    {
        var parts = new List<string>();
        if ((s.Modifiers & Win32.MOD_CONTROL) != 0) parts.Add("CTRL");
        if ((s.Modifiers & Win32.MOD_ALT) != 0) parts.Add("ALT");
        if ((s.Modifiers & Win32.MOD_SHIFT) != 0) parts.Add("SHIFT");
        if ((s.Modifiers & Win32.MOD_WIN) != 0) parts.Add("LOGO");
        parts.Add(Keys.Name(s.Vk));
        return string.Join('+', parts);
    }

    public override bool Bind(Shortcut toggle, Shortcut clear)
    {
        paused = false;
        if (bound)
        {
            return true; // a session can bind once; after that the desktop's own settings decide
        }
        bound = true;
        // The user may be looking at the desktop's dialog for a while: don't wait for it.
        Task.Run(() =>
        {
            try
            {
                Request("BindShortcuts", "oa(sa{sv})sa{sv}", (ref MessageWriter w, Dictionary<string, VariantValue> options) =>
                {
                    w.WriteObjectPath(session);
                    var list = w.WriteArrayStart(DBusType.Struct);
                    foreach (var (id, title, keys) in new[] { ("toggle", "Turn the pointer on or off", toggle), ("clear", "Clear the drawing", clear) })
                    {
                        w.WriteStructureStart();
                        w.WriteString(id);
                        w.WriteDictionary(new Dictionary<string, VariantValue> { ["description"] = title, ["preferred_trigger"] = Trigger(keys) });
                    }
                    w.WriteArrayEnd(list);
                    w.WriteString("");
                    w.WriteDictionary(options);
                }, 600_000);
            }
            catch (Exception e)
            {
                Log.Write($"portal shortcuts: {e.InnerException?.Message ?? e.Message}");
            }
        });
        return true;
    }

    public override void Unbind() => paused = true;

    public override void Dispose() => bus.Dispose();
}
