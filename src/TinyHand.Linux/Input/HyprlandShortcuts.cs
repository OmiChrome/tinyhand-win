using System.Net.Sockets;
using System.Text;
using TinyHand.Overlay;

namespace TinyHand.Input;

/// <summary>
/// Hyprland: bindings added at run time with hyprctl that run "tinyhand toggle". Newer versions are
/// configured in Lua and older ones in hyprlang, so both are tried. A config reload drops the
/// bindings; Hyprland announces it and they are added again.
/// </summary>
internal sealed class HyprlandShortcuts : ShortcutSource
{
    private readonly bool lua;
    private readonly object gate = new();
    private readonly Socket events;
    private readonly List<Binding> bound = new();
    private readonly List<Binding> activeBound = new();

    /// <param name="Flags">hyprlang letters: r = on release, n = also reaches the app, i = whatever else is held,
    /// t = still counts when something else was pressed meanwhile (a click would cancel the release otherwise).</param>
    private sealed record Binding(string Id, uint Modifiers, string Key, string Command, string Flags = "");

    public override string Name => lua ? "hyprland" : "hyprland (hyprlang)";
    public override bool HasEscape => true;
    public override bool HasInteract => true;

    public static ShortcutSource? TryOpen(OverlayEngine engine)
    {
        if (Environment.GetEnvironmentVariable("HYPRLAND_INSTANCE_SIGNATURE") is not { Length: > 0 } instance || !Tools.Exists("hyprctl"))
        {
            return null;
        }
        var folder = Path.Combine(Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR") ?? "/tmp", "hypr", instance);
        bool lua = Tools.Run("hyprctl", "eval", "local tinyhand = 1") == "ok";
        return new HyprlandShortcuts(Path.Combine(folder, ".socket2.sock"), lua);
    }

    private HyprlandShortcuts(string eventSocket, bool lua)
    {
        this.lua = lua;
        events = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        events.Connect(new UnixDomainSocketEndPoint(eventSocket));
        new Thread(Listen) { IsBackground = true, Name = "TinyHand hyprland" }.Start();
    }

    private void Listen()
    {
        try
        {
            using var reader = new StreamReader(new NetworkStream(events), Encoding.UTF8);
            while (reader.ReadLine() is { } line)
            {
                if (line.StartsWith("configreloaded", StringComparison.Ordinal))
                {
                    lock (gate)
                    {
                        foreach (var b in bound.Concat(activeBound))
                        {
                            Send(b);
                        }
                    }
                }
            }
        }
        catch (Exception e)
        {
            Log.Write($"hyprland events ended: {e.Message}");
        }
    }

    /// <summary>The running program itself: quicker to start than the AppImage file around it.</summary>
    private static string Shell(string command) => $"'{(Environment.ProcessPath ?? "tinyhand").Replace("'", "'\\''")}' {command}";

    private static string LuaText(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";

    private static string Modifiers(uint m, string separator)
    {
        var parts = new List<string>();
        if ((m & Win32.MOD_CONTROL) != 0) parts.Add("CTRL");
        if ((m & Win32.MOD_ALT) != 0) parts.Add("ALT");
        if ((m & Win32.MOD_SHIFT) != 0) parts.Add("SHIFT");
        if ((m & Win32.MOD_WIN) != 0) parts.Add("SUPER");
        return string.Join(separator, parts);
    }

    private bool Send(Binding b)
    {
        string? answer;
        if (lua)
        {
            var keys = b.Modifiers == 0 ? b.Key : $"{Modifiers(b.Modifiers, " + ")} + {b.Key}";
            var flags = new List<string>();
            if (b.Flags.Contains('r')) flags.Add("release = true");
            if (b.Flags.Contains('n')) flags.Add("non_consuming = true");
            if (b.Flags.Contains('i')) flags.Add("ignore_mods = true");
            if (b.Flags.Contains('t')) flags.Add("transparent = true");
            answer = Tools.Run("hyprctl", "eval",
                $"tinyhand_binds = tinyhand_binds or {{}}; tinyhand_binds[{LuaText(b.Id)}] = "
                + $"hl.bind({LuaText(keys)}, hl.dsp.exec_cmd({LuaText(Shell(b.Command))}), {{ {string.Join(", ", flags)} }})");
        }
        else
        {
            answer = Tools.Run("hyprctl", "keyword", "bind" + b.Flags, $"{Modifiers(b.Modifiers, " ")},{b.Key},exec,{Shell(b.Command)}");
        }
        if (answer == "ok")
        {
            return true;
        }
        Log.Write($"hyprland refused {b.Id}: {answer}");
        return false;
    }

    private bool Add(List<Binding> list, Binding b)
    {
        if (!Send(b))
        {
            return false;
        }
        list.Add(b);
        return true;
    }

    private void Remove(List<Binding> list)
    {
        foreach (var b in list)
        {
            if (lua)
            {
                Tools.Run("hyprctl", "eval", $"local b = (tinyhand_binds or {{}})[{LuaText(b.Id)}]; if b then b:remove(); tinyhand_binds[{LuaText(b.Id)}] = nil end");
            }
        }
        if (!lua)
        {
            foreach (var (mods, key) in list.Select(b => (b.Modifiers, b.Key)).Distinct())
            {
                Tools.Run("hyprctl", "keyword", "unbind", $"{Modifiers(mods, " ")},{key}");
            }
        }
        list.Clear();
    }

    private static Binding For(Shortcut s, string command) => new(command, s.Modifiers, Keys.Name(s.Vk), command);

    public override bool Bind(Shortcut toggle, Shortcut clear)
    {
        lock (gate)
        {
            Remove(bound);
            return Add(bound, For(toggle, "toggle")) & Add(bound, For(clear, "clear"));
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
            Add(activeBound, new Binding("escape", 0, "Escape", "off"));
            string? key = Preferences.InteractKey switch
            {
                InteractKey.Alt => "Alt",
                InteractKey.Ctrl => "Control",
                InteractKey.Shift => "Shift",
                _ => null,
            };
            foreach (var side in key == null ? Array.Empty<string>() : new[] { "_L", "_R" })
            {
                Add(activeBound, new Binding($"down{side}", 0, key + side, "interact-down", "nit"));
                Add(activeBound, new Binding($"up{side}", 0, key + side, "interact-up", "rnit"));
            }
        }
    }

    public override void Dispose() => events.Dispose();
}
