using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using Pulse.Core;

namespace Pulse.App.Services;

/// <summary>One command of the tray icon's menu.</summary>
internal sealed record TrayCommand(string Text, Action Run, bool IsDefault = false);

/// <summary>
/// Pulse's notification area icon (main UI thread): left click opens the settings, right click
/// a native menu that follows the Windows light/dark app mode. Comes back by itself when Explorer
/// restarts (TaskbarCreated) and retries while the taskbar is not there yet (early at logon).
/// </summary>
internal sealed unsafe partial class TrayIcon : IDisposable
{
    private const int WM_NULL = 0x0000;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WM_APP = 0x8000;
    private const int CallbackMessage = WM_APP + 1;
    private const int NIN_SELECT = 0x0400;
    private const int NIN_KEYSELECT = 0x0401;
    private const int NIN_BALLOONUSERCLICK = 0x0405;
    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETVERSION = 4;
    private const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_INFO = 0x10, NIF_SHOWTIP = 0x80;
    private const uint NIIF_INFO = 0x1, NIIF_WARNING = 0x2, NIIF_NOSOUND = 0x10, NIIF_RESPECT_QUIET_TIME = 0x80;
    private const uint NOTIFYICON_VERSION_4 = 4;
    private const uint MF_STRING = 0x0, MF_SEPARATOR = 0x800;
    private const uint TPM_RIGHTBUTTON = 0x2, TPM_RETURNCMD = 0x100, TPM_BOTTOMALIGN = 0x20;
    private const int SM_CXSMICON = 49;
    private const uint IconId = 1;

    private readonly HwndSource _source;
    private readonly uint _taskbarCreated;
    private readonly string _tip;
    private readonly IReadOnlyList<TrayCommand?> _menu; // null = separator
    private readonly Action _onClick;
    private readonly DispatcherTimer _retry;
    private nint _icon;
    private bool _added;
    private Action? _notificationClick;
    private int _attempts;

    /// <param name="menu">Menu items in order; null draws a separator.</param>
    public TrayIcon(string tip, Action onClick, IReadOnlyList<TrayCommand?> menu)
    {
        _tip = tip;
        _onClick = onClick;
        _menu = menu;
        _taskbarCreated = RegisterWindowMessage("TaskbarCreated");
        // A real (hidden) top-level window: message-only windows miss the TaskbarCreated broadcast.
        _source = new HwndSource(new HwndSourceParameters("Pulse.Tray") { WindowStyle = 0, Width = 0, Height = 0 });
        _source.AddHook(WndProc);
        _retry = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) => Add(), _source.Dispatcher);
        DarkMenus.Allow();
        Add();
    }

    private void Add()
    {
        _retry.Stop();
        if (_icon == 0) _icon = LoadAppIcon(_source.Handle);
        var data = NewData(NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP);
        _added = Shell_NotifyIcon(NIM_ADD, &data);
        if (!_added)
        {
            // Already there (we lost track after an error): take it over instead.
            _added = Shell_NotifyIcon(NIM_MODIFY, &data);
        }
        if (_added)
        {
            data.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, &data);
            Log.Info($"Tray icon added{(_attempts > 0 ? $" (attempt {_attempts + 1})" : "")}");
            _attempts = 0;
            return;
        }
        // Early at logon the taskbar may not exist yet; TaskbarCreated also brings us back.
        if (++_attempts <= 30)
        {
            if (_attempts == 1) Log.Warn("Tray icon could not be added yet; retrying every 2 s");
            _retry.Start();
        }
        else
        {
            Log.Warn("Tray icon: giving up after 30 attempts (TaskbarCreated will still retry)");
        }
    }

    /// <summary>
    /// A warning from the tray icon (a toast on Windows 11; held back during quiet time,
    /// e.g. while a game runs full screen). Clicking it does what clicking the icon does.
    /// </summary>
    public void ShowWarning(string title, string text) => ShowNotification(title, text, warning: true);

    /// <param name="sound">Off: a silent notification.</param>
    /// <param name="onClick">What clicking the notification does; null: what clicking the icon does.</param>
    public void ShowNotification(string title, string text, bool warning, bool sound = true, Action? onClick = null)
    {
        if (!_added)
        {
            Log.Warn($"Tray notification not shown (no tray icon): {title}: {text}");
            return;
        }
        _notificationClick = onClick;
        var data = NewData(NIF_INFO);
        data.dwInfoFlags = (warning ? NIIF_WARNING : NIIF_INFO) | NIIF_RESPECT_QUIET_TIME | (sound ? 0 : NIIF_NOSOUND);
        text.AsSpan(0, Math.Min(text.Length, 255)).CopyTo(new Span<char>(data.szInfo, 256));
        title.AsSpan(0, Math.Min(title.Length, 63)).CopyTo(new Span<char>(data.szInfoTitle, 64));
        if (!Shell_NotifyIcon(NIM_MODIFY, &data)) Log.Warn($"Tray notification failed: {title}");
    }

    private NOTIFYICONDATAW NewData(uint flags)
    {
        var data = new NOTIFYICONDATAW
        {
            cbSize = (uint)sizeof(NOTIFYICONDATAW),
            hWnd = _source.Handle,
            uID = IconId,
            uFlags = flags,
            uCallbackMessage = CallbackMessage,
            hIcon = _icon,
        };
        var tip = _tip.AsSpan(0, Math.Min(_tip.Length, 127));
        tip.CopyTo(new Span<char>(data.szTip, 128));
        return data;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == CallbackMessage)
        {
            handled = true;
            int evt = (int)(lParam & 0xFFFF);
            switch (evt)
            {
                case NIN_SELECT:
                case NIN_KEYSELECT:
                    Run(_onClick, "click");
                    break;
                case NIN_BALLOONUSERCLICK:
                    Run(_notificationClick ?? _onClick, "notification click");
                    break;
                case WM_CONTEXTMENU:
                    // Version 4: wParam holds the anchor point in screen coordinates.
                    ShowMenu((short)(wParam & 0xFFFF), (short)((wParam >> 16) & 0xFFFF));
                    break;
            }
        }
        else if (msg == (int)_taskbarCreated && _taskbarCreated != 0)
        {
            Log.Info("Tray icon: Explorer restarted, adding it again");
            _added = false;
            _attempts = 0;
            Add();
        }
        return 0;
    }

    private void ShowMenu(int x, int y)
    {
        nint menu = CreatePopupMenu();
        if (menu == 0) return;
        try
        {
            for (int i = 0; i < _menu.Count; i++)
            {
                if (_menu[i] is not { } item)
                {
                    AppendMenu(menu, MF_SEPARATOR, 0, null);
                    continue;
                }
                AppendMenu(menu, MF_STRING, (nuint)(i + 1), item.Text);
                if (item.IsDefault) SetMenuDefaultItem(menu, (uint)(i + 1), 0);
            }
            // Without being foreground the menu would not close when clicking elsewhere.
            SetForegroundWindow(_source.Handle);
            int chosen = (int)TrackPopupMenuEx(menu, TPM_RIGHTBUTTON | TPM_RETURNCMD | TPM_BOTTOMALIGN, x, y, _source.Handle, 0);
            PostMessage(_source.Handle, WM_NULL, 0, 0);
            if (chosen > 0 && chosen <= _menu.Count && _menu[chosen - 1] is { } command)
                Run(command.Run, command.Text);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private static void Run(Action action, string what)
    {
        try { action(); }
        catch (Exception ex) { Log.Error($"Tray icon: '{what}' failed", ex); }
    }

    /// <summary>The application icon (Assets/Pulse.ico) at the small-icon size of the window's DPI.</summary>
    private static nint LoadAppIcon(nint hwnd)
    {
        try
        {
            uint dpi = GetDpiForWindow(hwnd);
            int size = GetSystemMetricsForDpi(SM_CXSMICON, dpi == 0 ? 96 : dpi);
            var info = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/Pulse.ico"));
            using var stream = info.Stream;
            using var memory = new MemoryStream();
            stream.CopyTo(memory);
            return IconFile.Create(memory.ToArray(), size);
        }
        catch (Exception ex)
        {
            Log.Warn($"Tray icon: could not load the app icon ({ex.Message}); using the default one");
            return LoadIcon(0, 32512); // IDI_APPLICATION
        }
    }

    public void Dispose()
    {
        _retry.Stop();
        if (_added)
        {
            var data = NewData(0);
            Shell_NotifyIcon(NIM_DELETE, &data);
            _added = false;
        }
        if (_icon != 0)
        {
            DestroyIcon(_icon);
            _icon = 0;
        }
        _source.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NOTIFYICONDATAW
    {
        public uint cbSize;
        public nint hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public nint hIcon;
        public fixed char szTip[128];
        public uint dwState;
        public uint dwStateMask;
        public fixed char szInfo[256];
        public uint uVersion; // union with uTimeout
        public fixed char szInfoTitle[64];
        public uint dwInfoFlags;
        public Guid guidItem;
        public nint hBalloonIcon;
    }

    [LibraryImport("shell32.dll", EntryPoint = "Shell_NotifyIconW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool Shell_NotifyIcon(uint message, NOTIFYICONDATAW* data);

    [LibraryImport("user32.dll", EntryPoint = "RegisterWindowMessageW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterWindowMessage(string name);

    [LibraryImport("user32.dll")]
    private static partial nint CreatePopupMenu();

    [LibraryImport("user32.dll", EntryPoint = "AppendMenuW", StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AppendMenu(nint menu, uint flags, nuint id, string? text);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetMenuDefaultItem(nint menu, uint item, uint byPosition);

    [LibraryImport("user32.dll")]
    private static partial uint TrackPopupMenuEx(nint menu, uint flags, int x, int y, nint hwnd, nint parameters);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyMenu(nint menu);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetForegroundWindow(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "PostMessageW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool PostMessage(nint hwnd, int msg, nint wParam, nint lParam);

    [LibraryImport("user32.dll")]
    private static partial uint GetDpiForWindow(nint hwnd);

    [LibraryImport("user32.dll")]
    private static partial int GetSystemMetricsForDpi(int index, uint dpi);

    [LibraryImport("user32.dll", EntryPoint = "LoadIconW")]
    private static partial nint LoadIcon(nint instance, nint name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool DestroyIcon(nint icon);
}

/// <summary>Picks one image out of an .ico file and turns it into an HICON.</summary>
internal static unsafe partial class IconFile
{
    private const uint LR_DEFAULTCOLOR = 0;

    /// <summary>The image closest to <paramref name="size"/> (preferring larger: Windows scales down nicer).</summary>
    public static nint Create(byte[] ico, int size)
    {
        if (ico.Length < 6 || BitConverter.ToUInt16(ico, 2) != 1) throw new InvalidDataException("not an .ico file");
        int count = BitConverter.ToUInt16(ico, 4);
        int bestOffset = -1, bestLength = 0, bestSize = 0;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + 16 * i;
            if (entry + 16 > ico.Length) break;
            int w = ico[entry] == 0 ? 256 : ico[entry];
            int length = BitConverter.ToInt32(ico, entry + 8);
            int offset = BitConverter.ToInt32(ico, entry + 12);
            if (offset < 0 || length <= 0 || offset + length > ico.Length) continue;
            bool better = bestOffset < 0 ||
                          (w >= size && (bestSize < size || w < bestSize)) ||
                          (w < size && bestSize < size && w > bestSize);
            if (!better) continue;
            bestOffset = offset;
            bestLength = length;
            bestSize = w;
        }
        if (bestOffset < 0) throw new InvalidDataException("no usable image in the .ico file");
        fixed (byte* data = &ico[bestOffset])
        {
            nint icon = CreateIconFromResourceEx(data, (uint)bestLength, true, 0x00030000, size, size, LR_DEFAULTCOLOR);
            if (icon == 0) throw new InvalidDataException($"CreateIconFromResourceEx failed ({Marshal.GetLastPInvokeError()})");
            return icon;
        }
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint CreateIconFromResourceEx(byte* data, uint length, [MarshalAs(UnmanagedType.Bool)] bool icon,
        uint version, int width, int height, uint flags);
}

/// <summary>
/// Lets native popup menus follow the Windows light/dark app mode. Uses uxtheme's unnamed
/// exports (ordinal 135 SetPreferredAppMode, 136 FlushMenuThemes) as Explorer and Notepad++ do;
/// if they are missing, menus simply stay light.
/// </summary>
internal static partial class DarkMenus
{
    private static bool _done;

    public static void Allow()
    {
        if (_done) return;
        _done = true;
        try
        {
            nint uxtheme = LoadLibraryEx("uxtheme.dll", 0, 0x00000800); // LOAD_LIBRARY_SEARCH_SYSTEM32
            if (uxtheme == 0) return;
            nint setPreferredAppMode = GetProcAddress(uxtheme, 135);
            nint flushMenuThemes = GetProcAddress(uxtheme, 136);
            if (setPreferredAppMode == 0) return;
            unsafe
            {
                ((delegate* unmanaged<int, int>)setPreferredAppMode)(1); // AllowDark: follow the system setting
                if (flushMenuThemes != 0) ((delegate* unmanaged<void>)flushMenuThemes)();
            }
        }
        catch (Exception ex)
        {
            Log.Warn($"Dark menus unavailable: {ex.Message}");
        }
    }

    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryEx(string name, nint file, uint flags);

    [LibraryImport("kernel32.dll")]
    private static partial nint GetProcAddress(nint module, nint ordinal);
}
