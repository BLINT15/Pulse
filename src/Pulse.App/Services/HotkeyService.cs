using System.Runtime.InteropServices;
using System.Windows.Interop;
using Pulse.Core;
using Pulse.Core.Input;

namespace Pulse.App.Services;

/// <summary>
/// System-wide hotkeys (RegisterHotKey) on a hidden window of the main UI thread. Each hotkey
/// has a name ("mic-mute"), so the settings can change or clear it. While the settings window
/// records a new combination, <see cref="Suspend"/> takes them all away, so pressing the current
/// one is recorded instead of firing.
/// </summary>
internal sealed partial class HotkeyService : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int ERROR_HOTKEY_ALREADY_REGISTERED = 1409;

    private readonly HwndSource _source;
    private readonly Dictionary<string, Slot> _slots = new();
    private int _nextId = 1;
    private bool _suspended;

    public HotkeyService()
    {
        _source = new HwndSource(new HwndSourceParameters("Pulse.Hotkeys") { WindowStyle = 0, Width = 0, Height = 0 });
        _source.AddHook(WndProc);
    }

    /// <summary>Registers (or replaces, or with null removes) the hotkey called <paramref name="name"/>.</summary>
    /// <returns>Null if it works, otherwise why not (Hungarian, for the settings window).</returns>
    public string? Set(string name, Hotkey? key, Action action)
    {
        if (_slots.Remove(name, out var old)) Unregister(old);
        if (key is not { } k) return null;
        var slot = new Slot(_nextId++, k, action);
        _slots[name] = slot;
        if (!_suspended) Register(name, slot);
        return slot.Problem;
    }

    /// <summary>Why the hotkey <paramref name="name"/> does not work, or null.</summary>
    public string? Problem(string name) => _slots.TryGetValue(name, out var slot) ? slot.Problem : null;

    /// <summary>Takes every hotkey away (true) or gives them back (false).</summary>
    public void Suspend(bool suspend)
    {
        if (suspend == _suspended) return;
        _suspended = suspend;
        foreach (var (name, slot) in _slots)
        {
            if (suspend) Unregister(slot);
            else Register(name, slot);
        }
    }

    public string Describe() => _slots.Count == 0
        ? "hotkeys: none"
        : "hotkeys: " + string.Join(", ", _slots.Select(p => $"{p.Key}={p.Value.Key}{(p.Value.Registered ? "" : $" [{p.Value.Problem ?? "suspended"}]")}"));

    private void Register(string name, Slot slot)
    {
        if (KeyboardLayouts.AltGrCharacter(slot.Key) is { } typed)
        {
            // Ctrl+Alt is AltGr: registering it would stop that character from being typed anywhere.
            slot.Problem = $"A Ctrl+Alt egyben AltGr: ez a kombináció a(z) „{typed}” karaktert írja be, azt nem vehetjük el. Válassz másikat.";
            Log.Warn($"Hotkey {name} = {slot.Key} not registered: as AltGr it types '{typed}'");
            return;
        }
        if (RegisterHotKey(_source.Handle, slot.Id, (uint)slot.Key.Modifiers | MOD_NOREPEAT, (uint)slot.Key.VirtualKey))
        {
            slot.Registered = true;
            slot.Problem = null;
            Log.Info($"Hotkey {name} = {slot.Key} registered");
            return;
        }
        int error = Marshal.GetLastPInvokeError();
        slot.Problem = error == ERROR_HOTKEY_ALREADY_REGISTERED
            ? "Ezt a kombinációt már egy másik program használja."
            : $"Nem sikerült regisztrálni (hiba {error}).";
        Log.Warn($"Hotkey {name} = {slot.Key} could not be registered (error {error})");
    }

    private void Unregister(Slot slot)
    {
        if (!slot.Registered) return;
        UnregisterHotKey(_source.Handle, slot.Id);
        slot.Registered = false;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return 0;
        foreach (var (name, slot) in _slots)
        {
            if (slot.Id != (int)wParam) continue;
            handled = true;
            Log.Info($"Hotkey {name} ({slot.Key}) pressed");
            try { slot.Action(); }
            catch (Exception ex) { Log.Error($"Hotkey {name} failed", ex); }
            break;
        }
        return 0;
    }

    public void Dispose()
    {
        foreach (var slot in _slots.Values) Unregister(slot);
        _slots.Clear();
        _source.Dispose();
    }

    private sealed class Slot(int id, Hotkey key, Action action)
    {
        public int Id { get; } = id;
        public Hotkey Key { get; } = key;
        public Action Action { get; } = action;
        public bool Registered { get; set; }
        public string? Problem { get; set; }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterHotKey(nint hwnd, int id, uint modifiers, uint virtualKey);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool UnregisterHotKey(nint hwnd, int id);
}
