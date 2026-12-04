using System.Runtime.InteropServices;

namespace Pulse.Core.Input;

public enum LockKey { CapsLock, NumLock, ScrollLock, Insert }

public static partial class LockKeys
{
    public const int VK_CAPITAL = 0x14;
    public const int VK_INSERT = 0x2D;
    public const int VK_NUMLOCK = 0x90;
    public const int VK_SCROLL = 0x91;

    public static readonly LockKey[] All = [LockKey.CapsLock, LockKey.NumLock, LockKey.ScrollLock, LockKey.Insert];

    public static LockKey? FromVirtualKey(int vk) => vk switch
    {
        VK_CAPITAL => LockKey.CapsLock,
        VK_NUMLOCK => LockKey.NumLock,
        VK_SCROLL => LockKey.ScrollLock,
        VK_INSERT => LockKey.Insert,
        _ => null,
    };

    public static int VirtualKey(LockKey key) => key switch
    {
        LockKey.CapsLock => VK_CAPITAL,
        LockKey.NumLock => VK_NUMLOCK,
        LockKey.ScrollLock => VK_SCROLL,
        _ => VK_INSERT,
    };

    public static string DisplayName(LockKey key) => key switch
    {
        LockKey.CapsLock => "Caps Lock",
        LockKey.NumLock => "Num Lock",
        LockKey.ScrollLock => "Scroll Lock",
        _ => "Insert",
    };

    /// <summary>
    /// The toggle state. Reliable from any thread, even one that never sees keyboard messages:
    /// such threads read the system-wide state (verified: correct 25 ms after the press).
    /// </summary>
    public static bool IsOn(LockKey key) => (GetKeyState(VirtualKey(key)) & 1) != 0;

    public static string Describe() => string.Join(" ", All.Select(k => $"{k}={(IsOn(k) ? "on" : "off")}"));

    [LibraryImport("user32.dll")]
    private static partial short GetKeyState(int nVirtKey);
}

/// <summary>
/// Turns a stream of key events into lock-key presses: only the up-to-down transition counts,
/// auto-repeat while the key is held does not. A key-up that never arrived (the secure desktop
/// took the keyboard, for example) does not swallow the next press: a "repeat" after a pause
/// longer than any auto-repeat delay is a new press.
/// </summary>
public sealed class LockKeyTracker
{
    /// <summary>The longest initial auto-repeat delay Windows allows is 1 s.</summary>
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromMilliseconds(1100);

    private readonly bool[] _down = new bool[LockKeys.All.Length];
    private readonly long[] _lastEvent = new long[LockKeys.All.Length];

    /// <param name="nowMs">A monotonic clock in milliseconds (Environment.TickCount64).</param>
    /// <returns>The key when this event is a new press, otherwise null.</returns>
    public LockKey? OnKey(int vk, bool isUp, long nowMs)
    {
        if (LockKeys.FromVirtualKey(vk) is not { } key) return null;
        int i = (int)key;
        long since = nowMs - _lastEvent[i];
        _lastEvent[i] = nowMs;
        if (isUp)
        {
            _down[i] = false;
            return null;
        }
        bool repeat = _down[i] && since < RepeatWindow.TotalMilliseconds;
        _down[i] = true;
        return repeat ? null : key;
    }
}
