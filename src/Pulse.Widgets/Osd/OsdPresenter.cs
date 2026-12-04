using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Core.Input;
using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Flyouts;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Osd;

public enum OsdTone { Accent, Neutral, Critical }

/// <summary>What an on-screen indicator says: an icon, a title and a state ("Caps Lock" "bekapcsolva").</summary>
public sealed record OsdContent(string Glyph, OsdTone Tone, string Title, string State)
{
    private const string GlyphLocked = "\uE72E";
    private const string GlyphUnlocked = "\uE785";
    private const string GlyphMicrophone = "\uE720";
    private const string GlyphMicrophoneOff = "\uF781";

    public static OsdContent ForLockKey(LockKey key, bool on) =>
        new(on ? GlyphLocked : GlyphUnlocked, on ? OsdTone.Accent : OsdTone.Neutral, LockKeys.DisplayName(key), on ? "bekapcsolva" : "kikapcsolva");

    public static OsdContent ForMicrophone(bool muted) =>
        new(muted ? GlyphMicrophoneOff : GlyphMicrophone, muted ? OsdTone.Critical : OsdTone.Accent, "Mikrofon", muted ? "némítva" : "bekapcsolva");
}

/// <summary>
/// Briefly shows an indicator (lock keys, microphone mute) at the bottom center of the monitor
/// the user is working on (main UI thread). Never takes focus, lets clicks through, and stays
/// away while a full-screen app is in front. The window is closed when it hides, so nothing is
/// kept in memory between uses.
/// </summary>
public sealed partial class OsdPresenter
{
    public static readonly TimeSpan DefaultDuration = TimeSpan.FromSeconds(2); // as FluentFlyout's LockKeysDuration

    private readonly DispatcherTimer _hideTimer;
    private OsdWindow? _window;

    public OsdPresenter()
    {
        _hideTimer = new DispatcherTimer(DefaultDuration, DispatcherPriority.Normal, (_, _) => Hide(), Dispatcher.CurrentDispatcher);
        _hideTimer.Stop();
    }

    public TimeSpan Duration
    {
        get => _hideTimer.Interval;
        set => _hideTimer.Interval = value;
    }

    /// <summary>Show (or update) the indicator; returns a status line for the log and the control pipe.</summary>
    /// <param name="monitor">Any rectangle on the target monitor; default: where the user works.</param>
    public string Show(OsdContent content, RectPx? monitor = null)
    {
        if (FullscreenState.AppInFront())
        {
            Hide();
            return "not shown: a full-screen app is in front";
        }
        var area = MonitorAreas.FromRect(monitor ?? TargetRect());
        if (_window is { } old && (old.AreaName != area.Name || old.Dpi != area.Dpi))
        {
            old.Close();
            _window = null;
        }
        _window ??= new OsdWindow();
        var rect = _window.ShowContent(content, area);
        _hideTimer.Stop();
        _hideTimer.Start();
        return $"{content.Title} {content.State} at {rect} on {area.Name}";
    }

    public void Hide()
    {
        _hideTimer.Stop();
        _window?.Close();
        _window = null;
    }

    /// <summary>The foreground window's monitor; the cursor's when that is the desktop or minimized.</summary>
    private static RectPx TargetRect()
    {
        nint fg = GetForegroundWindow();
        if (fg != 0 && !IsIconic(fg) && !IsDesktop(fg) && GetWindowRect(fg, out var r) && r.Right > r.Left && r.Bottom > r.Top)
            return new RectPx(r.Left, r.Top, r.Right, r.Bottom);
        GetCursorPos(out var p);
        return new RectPx(p.X, p.Y, p.X + 1, p.Y + 1);
    }

    private static unsafe bool IsDesktop(nint hwnd)
    {
        char* name = stackalloc char[32];
        int n = GetClassName(hwnd, name, 32);
        return new ReadOnlySpan<char>(name, Math.Max(0, n)) is "Progman" or "WorkerW";
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X, Y;
    }

    [LibraryImport("user32.dll")]
    private static partial nint GetForegroundWindow();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsIconic(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetWindowRect(nint hwnd, out RECT rect);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetCursorPos(out POINT point);

    [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
    private static unsafe partial int GetClassName(nint hwnd, char* className, int maxCount);
}

/// <summary>The indicator itself: icon, key name and state on a rounded panel.</summary>
internal sealed partial class OsdWindow : Window
{
    private const double MarginAboveWorkArea = 48;

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily IconFont = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    private readonly Palette _palette = Palette.ForTaskbar(); // like Windows' own OSDs: follows the Windows mode
    private readonly TextBlock _icon, _name, _state;
    private readonly Border _content;

    public OsdWindow()
    {
        Title = "Pulse – billentyűjelző";
        WindowStyle = WindowStyle.ToolWindow;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        SizeToContent = SizeToContent.Manual;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        _icon = new TextBlock { FontFamily = IconFont, FontSize = 16, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 1, 10, 0) };
        _name = new TextBlock { FontFamily = TextFont, FontSize = 14, FontWeight = FontWeights.SemiBold, Foreground = _palette.Foreground, VerticalAlignment = VerticalAlignment.Center };
        _state = new TextBlock { FontFamily = TextFont, FontSize = 14, Foreground = _palette.Secondary, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(_icon);
        row.Children.Add(_name);
        row.Children.Add(_state);
        _content = new Border { Padding = new Thickness(16, 11, 20, 12), Child = row };
        Content = _content;

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            SetWindowLongPtr(hwnd, GWL_STYLE, GetWindowLongPtr(hwnd, GWL_STYLE) & ~WS_SYSMENU);
            SetWindowLongPtr(hwnd, GWL_EXSTYLE, GetWindowLongPtr(hwnd, GWL_EXSTYLE) | WS_EX_NOACTIVATE | WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW);
            // DWM draws the acrylic backdrop only for active windows; this one never activates, so it
            // gets DWM's flat fallback fill (with the rounded corners and the shadow), as Windows' own
            // inactive flyouts do. Faking the active state only lit up the caption strip.
            if (!Backdrop.Apply(hwnd, dark: !_palette.IsLight)) Background = _palette.SolidFlyoutBackground;
        };
    }

    public string AreaName { get; private set; } = "";

    public uint Dpi { get; private set; }

    /// <summary>Fill in, size to content and place at the bottom center of the area's work area.</summary>
    public RectPx ShowContent(OsdContent content, MonitorAreas.MonitorArea area)
    {
        _icon.Text = content.Glyph;
        _icon.Foreground = content.Tone switch
        {
            OsdTone.Accent => _palette.Normal,
            OsdTone.Critical => _palette.Critical,
            _ => _palette.Secondary,
        };
        _name.Text = content.Title;
        _state.Text = content.State;

        var hwnd = new WindowInteropHelper(this).EnsureHandle();
        if (!IsVisible)
        {
            // Onto the target monitor first, so WPF measures with that monitor's DPI.
            SetWindowPos(hwnd, 0, area.WorkArea.Left + 16, area.WorkArea.Top + 16, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        }
        _content.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        int width = (int)Math.Ceiling(_content.DesiredSize.Width * area.Scale);
        int height = (int)Math.Ceiling(_content.DesiredSize.Height * area.Scale);
        var work = area.WorkArea;
        int x = work.Left + (work.Width - width) / 2;
        int y = work.Bottom - height - (int)Math.Round(MarginAboveWorkArea * area.Scale);
        Width = width / area.Scale;
        Height = height / area.Scale;
        SetWindowPos(hwnd, HWND_TOPMOST, x, y, width, height, SWP_NOACTIVATE);
        AreaName = area.Name;
        Dpi = area.Dpi;

        if (!IsVisible)
        {
            Show(); // ShowActivated = false: SW_SHOWNA
        }
        return new RectPx(x, y, x + width, y + height);
    }

    private const int GWL_STYLE = -16;
    private const int GWL_EXSTYLE = -20;
    private const nint WS_SYSMENU = 0x00080000;
    private const nint WS_EX_TRANSPARENT = 0x00000020;
    private const nint WS_EX_TOOLWINDOW = 0x00000080;
    private const nint WS_EX_NOACTIVATE = 0x08000000;
    private const uint SWP_NOSIZE = 0x0001;
    private const uint SWP_NOZORDER = 0x0004;
    private const uint SWP_NOACTIVATE = 0x0010;
    private static readonly nint HWND_TOPMOST = -1;

    [LibraryImport("user32.dll", EntryPoint = "GetWindowLongPtrW")]
    private static partial nint GetWindowLongPtr(nint hWnd, int nIndex);

    [LibraryImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static partial nint SetWindowLongPtr(nint hWnd, int nIndex, nint dwNewLong);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

}
