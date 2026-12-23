namespace TinyHand.Native;

/// <summary>
/// The few Win32 names the shared settings code uses. The modifier flags are what settings.json
/// stores on both systems; on Linux <see cref="Shortcut.Vk"/> holds an X keysym, which for letters
/// and digits is the same number as the Windows key code.
/// </summary>
internal static class Win32
{
    public const uint MOD_ALT = 1;
    public const uint MOD_CONTROL = 2;
    public const uint MOD_SHIFT = 4;
    public const uint MOD_WIN = 8;

    public const int VK_SHIFT = 0x10;
    public const int VK_CONTROL = 0x11;
    public const int VK_MENU = 0x12;

    /// <summary>Held keys come from the overlay's input backend instead.</summary>
    public static bool KeyDown(int vk) => false;
}
