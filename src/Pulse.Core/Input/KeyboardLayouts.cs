using System.Runtime.InteropServices;

namespace Pulse.Core.Input;

/// <summary>What the installed keyboard layouts do with a key combination.</summary>
public static unsafe partial class KeyboardLayouts
{
    private const int VK_SHIFT = 0x10, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_LSHIFT = 0xA0, VK_LCONTROL = 0xA2, VK_RMENU = 0xA5;
    private const uint MAPVK_VK_TO_VSC = 0;
    private const uint ToUnicodeNoStateChange = 4; // Windows 10 1607+: leaves dead-key state alone

    /// <summary>
    /// Ctrl+Alt is AltGr, so on many layouts Ctrl+Alt+letter types a character (Hungarian:
    /// AltGr+M is "&lt;"). A global hotkey there would swallow that character everywhere.
    /// Returns the character typed in any installed layout, or null if none (or unknown).
    /// </summary>
    public static string? AltGrCharacter(Hotkey key)
    {
        try { return Find(key); }
        catch (Exception ex)
        {
            Log.Warn($"Keyboard layouts: could not check {key}: {ex.Message}");
            return null;
        }
    }

    private static string? Find(Hotkey key)
    {
        const HotkeyModifiers altGr = HotkeyModifiers.Ctrl | HotkeyModifiers.Alt;
        if ((key.Modifiers & altGr) != altGr || key.Modifiers.HasFlag(HotkeyModifiers.Win)) return null;

        int count = GetKeyboardLayoutList(0, null);
        if (count <= 0) return null;
        var layouts = new nint[count];
        fixed (nint* list = layouts) count = GetKeyboardLayoutList(count, list);

        byte* state = stackalloc byte[256];
        new Span<byte>(state, 256).Clear();
        state[VK_CONTROL] = state[VK_LCONTROL] = state[VK_MENU] = state[VK_RMENU] = 0x80;
        if (key.Modifiers.HasFlag(HotkeyModifiers.Shift)) state[VK_SHIFT] = state[VK_LSHIFT] = 0x80;

        char* buffer = stackalloc char[8];
        foreach (var layout in layouts.AsSpan(0, Math.Max(0, count)))
        {
            uint vk = (uint)key.VirtualKey;
            int n = ToUnicodeEx(vk, MapVirtualKeyEx(vk, MAPVK_VK_TO_VSC, layout), state, buffer, 8, ToUnicodeNoStateChange, layout);
            if (n == 0) continue;
            // Negative: a dead key (an accent waiting for the next letter), still typing.
            var text = new string(buffer, 0, Math.Max(1, Math.Abs(n)));
            if (!char.IsControl(text[0])) return text;
        }
        return null;
    }

    [LibraryImport("user32.dll")]
    private static partial int GetKeyboardLayoutList(int count, nint* list);

    [LibraryImport("user32.dll", EntryPoint = "MapVirtualKeyExW")]
    private static partial uint MapVirtualKeyEx(uint code, uint mapType, nint layout);

    [LibraryImport("user32.dll")]
    private static partial int ToUnicodeEx(uint vk, uint scanCode, byte* keyState, char* buffer, int bufferSize, uint flags, nint layout);
}
