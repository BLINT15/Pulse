using System.Runtime.InteropServices;

namespace Pulse.Core;

/// <summary>
/// Whether a full-screen app (game, video, presentation) is in front. The shell's answer
/// (SHQueryUserNotificationState) is the base, but its QUNS_BUSY is not taken on its own: on
/// some machines the shell reports it after a click on the desktop or the taskbar (seen with an
/// overlay window covering the main monitor) and keeps it while ordinary windows are in front.
/// So "busy" counts only when the foreground window itself covers its monitor and is not the
/// desktop or a taskbar. A D3D full-screen game and presentation mode are taken as reported.
/// Windows does not say on which monitor, so the answer applies to all of them.
/// </summary>
public static partial class FullscreenState
{
    private const int QunsBusy = 2;
    private const int QunsRunningD3dFullScreen = 3;
    private const int QunsPresentationMode = 4;
    private const uint MonitorDefaultToNearest = 2;

    public static bool AppInFront() =>
        SHQueryUserNotificationState(out int state) == 0 && Decide(state, ForegroundCoversItsMonitor);

    /// <summary>The decision without the system calls: the shell's state, then the foreground check for "busy".</summary>
    public static bool Decide(int shellState, Func<bool> foregroundCoversItsMonitor) => shellState switch
    {
        QunsRunningD3dFullScreen or QunsPresentationMode => true,
        QunsBusy => foregroundCoversItsMonitor(),
        _ => false,
    };

    /// <summary>The desktop (which spans every monitor) and the taskbars: never a full-screen app.</summary>
    public static bool IsShellWindow(string className) =>
        className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd";

    /// <summary>True when the window rectangle reaches every edge of the monitor (both in physical pixels).</summary>
    public static bool Covers((int Left, int Top, int Right, int Bottom) window, (int Left, int Top, int Right, int Bottom) monitor) =>
        window.Left <= monitor.Left && window.Top <= monitor.Top && window.Right >= monitor.Right && window.Bottom >= monitor.Bottom;

    private static unsafe bool ForegroundCoversItsMonitor()
    {
        nint hwnd = GetForegroundWindow();
        if (hwnd == 0 || IsIconic(hwnd)) return false;

        char* name = stackalloc char[64];
        int length = GetClassNameW(hwnd, name, 64);
        if (IsShellWindow(new string(name, 0, Math.Max(0, length)))) return false;

        nint monitor = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
        var info = new MonitorInfo { Size = sizeof(MonitorInfo) };
        if (monitor == 0 || !GetMonitorInfoW(monitor, ref info) || !GetWindowRect(hwnd, out var window)) return false;
        return Covers((window.Left, window.Top, window.Right, window.Bottom),
                      (info.Monitor.Left, info.Monitor.Top, info.Monitor.Right, info.Monitor.Bottom));
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo
    {
        public int Size;
        public NativeRect Monitor;
        public NativeRect Work;
        public uint Flags;
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    private static unsafe partial int GetClassNameW(nint hwnd, char* name, int max);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out NativeRect rect);

    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint hwnd, uint flags);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfoW(nint monitor, ref MonitorInfo info);
}
