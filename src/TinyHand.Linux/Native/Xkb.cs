using System.Runtime.InteropServices;

namespace TinyHand.Native;

/// <summary>Turns key codes into keysyms with the user's keyboard layout (libxkbcommon).</summary>
internal sealed unsafe partial class Xkb
{
    private const string Lib = "libxkbcommon.so.0";

    [LibraryImport(Lib)]
    private static partial IntPtr xkb_context_new(int flags);
    [LibraryImport(Lib)]
    private static partial IntPtr xkb_keymap_new_from_string(IntPtr context, byte* text, int format, int flags);
    [LibraryImport(Lib)]
    private static partial int xkb_keymap_key_get_syms_by_level(IntPtr keymap, uint key, uint layout, uint level, uint** syms);
    [LibraryImport(Lib)]
    private static partial void xkb_keymap_unref(IntPtr keymap);

    private static IntPtr context;
    private static bool unavailable;
    private IntPtr keymap;

    /// <summary>Load the keymap the compositor sent (a zero-terminated text file).</summary>
    public void Load(int fd, uint size)
    {
        if (fd < 0)
        {
            return;
        }
        void* text = Libc.mmap(null, size, 1, 2, fd, 0);
        Libc.close(fd);
        if ((nint)text == -1 || unavailable)
        {
            return;
        }
        try
        {
            if (context == IntPtr.Zero)
            {
                context = xkb_context_new(0);
            }
            var next = xkb_keymap_new_from_string(context, (byte*)text, 1, 0);
            if (next != IntPtr.Zero)
            {
                if (keymap != IntPtr.Zero)
                {
                    xkb_keymap_unref(keymap);
                }
                keymap = next;
            }
        }
        catch (DllNotFoundException)
        {
            unavailable = true;
            Log.Write("libxkbcommon not found; shortcuts assume a QWERTY layout");
        }
        finally
        {
            Libc.munmap(text, size);
        }
    }

    /// <summary>The unshifted keysym of a Linux key code (KEY_* from input-event-codes.h).</summary>
    public uint Keysym(uint evdevCode)
    {
        if (keymap != IntPtr.Zero)
        {
            uint* syms;
            if (xkb_keymap_key_get_syms_by_level(keymap, evdevCode + 8, 0, 0, &syms) > 0)
            {
                return syms[0];
            }
        }
        return Qwerty(evdevCode);
    }

    private static uint Qwerty(uint code)
    {
        const string letters = "\0\u001b1234567890-=\b\tqwertyuiop[]\r\0asdfghjkl;'`\0\\zxcvbnm,./";
        return code switch
        {
            1 => Keys.Escape,
            >= 59 and <= 68 => Keys.F1 + (code - 59),
            87 => Keys.F1 + 10,
            88 => Keys.F1 + 11,
            29 => Keys.ControlL,
            97 => Keys.ControlR,
            56 => Keys.AltL,
            100 => Keys.AltR,
            42 => Keys.ShiftL,
            54 => Keys.ShiftR,
            125 => Keys.SuperL,
            126 => Keys.SuperR,
            57 => ' ',
            _ => code < letters.Length ? letters[(int)code] : 0u,
        };
    }
}

/// <summary>X keysyms used by TinyHand.</summary>
internal static class Keys
{
    public const uint Escape = 0xFF1B;
    public const uint F1 = 0xFFBE;
    public const uint ShiftL = 0xFFE1, ShiftR = 0xFFE2;
    public const uint ControlL = 0xFFE3, ControlR = 0xFFE4;
    public const uint AltL = 0xFFE9, AltR = 0xFFEA;
    public const uint SuperL = 0xFFEB, SuperR = 0xFFEC;

    /// <summary>Saved shortcuts use upper-case letters, like Windows; keymaps report lower case.</summary>
    public static uint Normalize(uint keysym) => keysym is >= 'A' and <= 'Z' ? keysym + 32 : keysym;

    public static bool Matches(this InteractKey key, uint keysym) => key switch
    {
        InteractKey.Alt => keysym is AltL or AltR or 0xFFE7 or 0xFFE8,
        InteractKey.Ctrl => keysym is ControlL or ControlR,
        InteractKey.Shift => keysym is ShiftL or ShiftR,
        _ => false,
    };

    /// <summary>The key's bit in an X or xkb modifier mask (0 = off).</summary>
    public static uint Mask(this InteractKey key) => key switch
    {
        InteractKey.Alt => 8,
        InteractKey.Ctrl => 4,
        InteractKey.Shift => 1,
        _ => 0,
    };

    /// <summary>MOD_* flags of a shortcut as an X / xkb modifier mask.</summary>
    public static uint Mask(uint modifiers) =>
        ((modifiers & Win32.MOD_SHIFT) != 0 ? 1u : 0) | ((modifiers & Win32.MOD_CONTROL) != 0 ? 4u : 0)
        | ((modifiers & Win32.MOD_ALT) != 0 ? 8u : 0) | ((modifiers & Win32.MOD_WIN) != 0 ? 64u : 0);

    /// <summary>The xkb name sway and Hyprland use for a keysym.</summary>
    public static string Name(uint keysym)
    {
        keysym = Normalize(keysym);
        if (keysym is >= 'a' and <= 'z' or >= '0' and <= '9')
        {
            return ((char)keysym).ToString();
        }
        if (keysym is >= F1 and < F1 + 24)
        {
            return $"F{keysym - F1 + 1}";
        }
        return Named.FirstOrDefault(n => n.Sym == keysym).Name ?? $"0x{keysym:x}";
    }

    /// <summary>Keysym, xkb name, and the name shown on the keycap.</summary>
    public static readonly (uint Sym, string Name, string Label)[] Named =
    {
        (Escape, "Escape", "Esc"), (0x20, "space", "Space"), (0xFF0D, "Return", "Enter"), (0xFF08, "BackSpace", "Backspace"),
        (0xFF09, "Tab", "Tab"), (0xFFFF, "Delete", "Delete"), (0xFF63, "Insert", "Insert"), (0xFF50, "Home", "Home"),
        (0xFF57, "End", "End"), (0xFF55, "Prior", "PgUp"), (0xFF56, "Next", "PgDn"), (0xFF51, "Left", "Left"),
        (0xFF52, "Up", "Up"), (0xFF53, "Right", "Right"), (0xFF54, "Down", "Down"), (0x2C, "comma", ","),
        (0x2E, "period", "."), (0x2D, "minus", "-"), (0x3D, "equal", "="), (0x2F, "slash", "/"), (0x3B, "semicolon", ";"),
        (0x27, "apostrophe", "'"), (0x5B, "bracketleft", "["), (0x5D, "bracketright", "]"), (0x5C, "backslash", "\\"),
        (0x60, "grave", "`"), (AltL, "Alt_L", "Alt"), (AltR, "Alt_R", "Alt"), (ControlL, "Control_L", "Ctrl"),
        (ControlR, "Control_R", "Ctrl"), (ShiftL, "Shift_L", "Shift"), (ShiftR, "Shift_R", "Shift"),
        (0xFF61, "Print", "Print"), (0xFF13, "Pause", "Pause"), (0xFF67, "Menu", "Menu"),
    };
}
