using System.Runtime.InteropServices;
using System.Windows.Interop;
using Pulse.Core;
using Pulse.Taskbar;

namespace Pulse.App.Services;

/// <summary>
/// Hidden top-level window on the main thread that receives shell broadcasts:
/// TaskbarCreated (Explorer restarted), display and work-area changes.
/// (Message-only windows do not receive broadcasts, hence a real hidden window.)
/// </summary>
internal sealed partial class SystemEventsWindow : IDisposable
{
    private const int WM_SETTINGCHANGE = 0x001A;
    private const int WM_DISPLAYCHANGE = 0x007E;
    private const int SPI_SETWORKAREA = 0x002F;
    private const int WM_POWERBROADCAST = 0x0218;
    private const int PBT_APMSUSPEND = 0x0004, PBT_APMRESUMESUSPEND = 0x0007, PBT_APMRESUMEAUTOMATIC = 0x0012;

    private readonly TaskbarManager _manager;
    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;

    public SystemEventsWindow(TaskbarManager manager)
    {
        _manager = manager;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        var parameters = new HwndSourceParameters("Pulse.SystemEvents")
        {
            WindowStyle = 0, // WS_OVERLAPPED, never shown
            Width = 0,
            Height = 0,
        };
        _source = new HwndSource(parameters);
        _source.AddHook(WndProc);
        Log.Info($"System events window ready (TaskbarCreated=0x{_taskbarCreated:X})");
    }

    /// <summary>Main UI thread: the PC is going to sleep or hibernate.</summary>
    public event Action? Suspending;

    /// <summary>Main UI thread: the PC woke up (may come twice per wake).</summary>
    public event Action? Resumed;

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == (int)_taskbarCreated && _taskbarCreated != 0)
        {
            _manager.RequestRebuild("TaskbarCreated: Explorer restarted");
        }
        else if (msg == WM_DISPLAYCHANGE)
        {
            _manager.RequestRebuild("WM_DISPLAYCHANGE");
        }
        else if (msg == WM_POWERBROADCAST)
        {
            switch ((int)wParam)
            {
                case PBT_APMSUSPEND:
                    Log.Info("Power: going to sleep");
                    Suspending?.Invoke();
                    break;
                case PBT_APMRESUMEAUTOMATIC or PBT_APMRESUMESUSPEND:
                    Resumed?.Invoke();
                    break;
            }
        }
        else if (msg == WM_SETTINGCHANGE)
        {
            string? area = lParam != 0 ? Marshal.PtrToStringUni(lParam) : null;
            if ((int)wParam == SPI_SETWORKAREA || area is "TraySettings")
                _manager.RequestReprobe($"WM_SETTINGCHANGE {(area ?? $"spi=0x{(int)wParam:X}")}");
        }
        return 0;
    }

    public void Dispose() => _source.Dispose();

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string lpString);
}
