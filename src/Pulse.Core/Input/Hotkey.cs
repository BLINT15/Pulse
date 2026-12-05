using System.Diagnostics.CodeAnalysis;

namespace Pulse.Core.Input;

[Flags]
public enum HotkeyModifiers
{
    None = 0,
    Alt = 0x1,    // MOD_ALT
    Ctrl = 0x2,   // MOD_CONTROL
    Shift = 0x4,  // MOD_SHIFT
    Win = 0x8,    // MOD_WIN
}

/// <summary>A global hotkey as RegisterHotKey wants it, written like "Ctrl+Alt+M".</summary>
public readonly record struct Hotkey(HotkeyModifiers Modifiers, int VirtualKey)
{
    private static readonly (string Name, int Vk)[] Named =
    [
        ("Enter", 0x0D), ("Backspace", 0x08), ("Tab", 0x09), ("Esc", 0x1B),
        ("Space", 0x20), ("PageUp", 0x21), ("PageDown", 0x22), ("End", 0x23), ("Home", 0x24),
        ("Left", 0x25), ("Up", 0x26), ("Right", 0x27), ("Down", 0x28),
        ("Insert", 0x2D), ("Delete", 0x2E), ("Pause", 0x13), ("ScrollLock", 0x91),
        ("NumPad0", 0x60), ("NumPad1", 0x61), ("NumPad2", 0x62), ("NumPad3", 0x63), ("NumPad4", 0x64),
        ("NumPad5", 0x65), ("NumPad6", 0x66), ("NumPad7", 0x67), ("NumPad8", 0x68), ("NumPad9", 0x69),
        ("Multiply", 0x6A), ("Add", 0x6B), ("Subtract", 0x6D), ("Decimal", 0x6E), ("Divide", 0x6F),
    ];

    /// <summary>Needs a key plus at least one modifier, except for keys nobody types with (F13+, Pause...).</summary>
    public bool IsValid =>
        VirtualKey != 0 && (Modifiers != HotkeyModifiers.None || VirtualKey is >= 0x7C and <= 0x87 or 0x13 or 0x91);

    public static bool TryParse(string? text, [NotNullWhen(true)] out Hotkey? hotkey)
    {
        hotkey = null;
        if (string.IsNullOrWhiteSpace(text)) return false;
        var mods = HotkeyModifiers.None;
        int vk = 0;
        foreach (var raw in text.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            switch (raw.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= HotkeyModifiers.Ctrl; continue;
                case "alt": mods |= HotkeyModifiers.Alt; continue;
                case "shift": mods |= HotkeyModifiers.Shift; continue;
                case "win" or "windows": mods |= HotkeyModifiers.Win; continue;
            }
            if (vk != 0) return false; // two keys
            vk = KeyFromName(raw);
            if (vk == 0) return false;
        }
        var result = new Hotkey(mods, vk);
        if (!result.IsValid) return false;
        hotkey = result;
        return true;
    }

    public override string ToString()
    {
        var parts = new List<string>(5);
        if (Modifiers.HasFlag(HotkeyModifiers.Ctrl)) parts.Add("Ctrl");
        if (Modifiers.HasFlag(HotkeyModifiers.Alt)) parts.Add("Alt");
        if (Modifiers.HasFlag(HotkeyModifiers.Shift)) parts.Add("Shift");
        if (Modifiers.HasFlag(HotkeyModifiers.Win)) parts.Add("Win");
        parts.Add(KeyName(VirtualKey));
        return string.Join("+", parts);
    }

    public static string KeyName(int vk) => vk switch
    {
        >= 0x41 and <= 0x5A or >= 0x30 and <= 0x39 => ((char)vk).ToString(),
        >= 0x70 and <= 0x87 => $"F{vk - 0x6F}",
        _ => Named.FirstOrDefault(n => n.Vk == vk).Name ?? $"0x{vk:X2}",
    };

    public static int KeyFromName(string name)
    {
        if (name.Length == 1 && char.IsAsciiLetterOrDigit(name[0])) return char.ToUpperInvariant(name[0]);
        if (name.Length is 2 or 3 && (name[0] is 'F' or 'f') && int.TryParse(name.AsSpan(1), out int f) && f is >= 1 and <= 24)
            return 0x6F + f;
        foreach (var (n, vk) in Named)
            if (string.Equals(n, name, StringComparison.OrdinalIgnoreCase)) return vk;
        return 0;
    }
}
