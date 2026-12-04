using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Core.Input;

namespace Pulse.App.Services;

/// <summary>
/// Notices Caps / Num / Scroll Lock and Insert presses anywhere in the session (main UI thread).
/// Uses Raw Input with RIDEV_INPUTSINK rather than a low-level keyboard hook: the system only
/// posts us a copy of each key event, so a busy or frozen Pulse can never delay anyone's typing.
/// The toggle state is read shortly after the press, once Windows has applied it.
/// </summary>
internal sealed unsafe partial class LockKeyWatcher : IDisposable
{
    private static readonly TimeSpan ReadDelay = TimeSpan.FromMilliseconds(30);

    private const int WM_INPUT = 0x00FF;
    private const uint RID_INPUT = 0x10000003;
    private const uint RIM_TYPEKEYBOARD = 1;
    private const uint RIDEV_REMOVE = 0x00000001;
    private const uint RIDEV_INPUTSINK = 0x00000100;
    private const ushort RI_KEY_BREAK = 1;
    private const ushort RI_KEY_E1 = 4;
    private const ushort HID_USAGE_PAGE_GENERIC = 0x01;
    private const ushort HID_USAGE_GENERIC_KEYBOARD = 0x06;

    private readonly HwndSource _source;
    private readonly LockKeyTracker _tracker = new();
    private readonly DispatcherTimer _readTimer;
    private readonly bool _registered;
    private LockKey _pending;
    private string _pendingSource = "";
    private long _presses;

    public LockKeyWatcher()
    {
        // A hidden top-level window (never shown) as the raw input target.
        _source = new HwndSource(new HwndSourceParameters("Pulse.LockKeys") { WindowStyle = 0, Width = 0, Height = 0 });
        _source.AddHook(WndProc);
        _readTimer = new DispatcherTimer(ReadDelay, DispatcherPriority.Normal, (_, _) => ReadPending(), _source.Dispatcher);
        _readTimer.Stop();

        var device = new RAWINPUTDEVICE
        {
            UsagePage = HID_USAGE_PAGE_GENERIC,
            Usage = HID_USAGE_GENERIC_KEYBOARD,
            Flags = RIDEV_INPUTSINK,
            Target = _source.Handle,
        };
        _registered = RegisterRawInputDevices(&device, 1, (uint)sizeof(RAWINPUTDEVICE));
        if (_registered) Log.Info($"Lock keys: listening (raw input). {LockKeys.Describe()}");
        else Log.Warn($"Lock keys: RegisterRawInputDevices failed ({Marshal.GetLastPInvokeError()}), no lock-key indicator");
    }

    /// <summary>Raised on the main UI thread with the state after the press.</summary>
    public event Action<LockKey, bool>? Toggled;

    public string Describe() =>
        $"lock keys: {(_registered ? "listening" : "NOT registered")} presses={Interlocked.Read(ref _presses)} {LockKeys.Describe()}";

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        // Not handled: DefWindowProc must still see WM_INPUT to release the input data.
        if (msg == WM_INPUT) OnInput(lParam);
        return 0;
    }

    private void OnInput(nint handle)
    {
        // RAWINPUTHEADER (24 bytes on x64) + RAWKEYBOARD (16 bytes).
        byte* buffer = stackalloc byte[64];
        uint size = 64;
        uint headerSize = (uint)(8 + 2 * IntPtr.Size);
        if (GetRawInputData(handle, RID_INPUT, buffer, ref size, headerSize) == unchecked((uint)-1)) return;
        if (*(uint*)buffer != RIM_TYPEKEYBOARD || size < headerSize + 16) return;

        byte* keyboard = buffer + headerSize;
        ushort makeCode = *(ushort*)keyboard;
        ushort flags = *(ushort*)(keyboard + 2);
        ushort vkey = *(ushort*)(keyboard + 6);
        if ((flags & RI_KEY_E1) != 0) return; // Pause/Break's E1 sequence, never a lock key

        if (_tracker.OnKey(vkey, isUp: (flags & RI_KEY_BREAK) != 0, Environment.TickCount64) is { } key)
        {
            Interlocked.Increment(ref _presses);
            nint device = *(nint*)(buffer + 8);
            // Device 0: injected by software (SendInput), not a physical keyboard.
            _pendingSource = $"vk=0x{vkey:X2} scan=0x{makeCode:X2} flags={flags} {(device == 0 ? "injected" : $"device=0x{device:X}")}";
            _pending = key;
            _readTimer.Stop();
            _readTimer.Start();
        }
    }

    private void ReadPending()
    {
        _readTimer.Stop();
        bool on = LockKeys.IsOn(_pending);
        Log.Info($"Lock keys: {_pending} {(on ? "on" : "off")} ({_pendingSource})");
        try { Toggled?.Invoke(_pending, on); }
        catch (Exception ex) { Log.Error("Lock keys: indicator failed", ex); }
    }

    public void Dispose()
    {
        _readTimer.Stop();
        if (_registered)
        {
            var device = new RAWINPUTDEVICE { UsagePage = HID_USAGE_PAGE_GENERIC, Usage = HID_USAGE_GENERIC_KEYBOARD, Flags = RIDEV_REMOVE };
            RegisterRawInputDevices(&device, 1, (uint)sizeof(RAWINPUTDEVICE));
        }
        _source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICE
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public nint Target;
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RegisterRawInputDevices(RAWINPUTDEVICE* devices, uint count, uint size);

    [LibraryImport("user32.dll")]
    private static partial uint GetRawInputData(nint rawInput, uint command, void* data, ref uint size, uint headerSize);
}
