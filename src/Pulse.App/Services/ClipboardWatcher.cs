using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Core.Clipboard;

namespace Pulse.App.Services;

/// <summary>
/// Records copied texts into a <see cref="ClipboardHistory"/> (main UI thread). Listens with
/// AddClipboardFormatListener, so it costs nothing until something is copied. Respects the
/// formats password managers and Windows use to keep a copy out of clipboard tools
/// ("ExcludeClipboardContentFromMonitorProcessing", "Clipboard Viewer Ignore",
/// "CanIncludeInClipboardHistory" = 0). Only text is recorded.
/// </summary>
internal sealed unsafe partial class ClipboardWatcher : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint CF_UNICODETEXT = 13;
    private const uint GMEM_MOVEABLE = 0x0002;
    private const int MaxOpenAttempts = 5;

    private static readonly uint ExcludeFormat = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint ViewerIgnoreFormat = RegisterClipboardFormat("Clipboard Viewer Ignore");
    private static readonly uint HistoryFormat = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    private readonly ClipboardHistory _history;
    private readonly HwndSource _source;
    private readonly DispatcherTimer _retry;
    private int _attempts;
    private bool _listening;

    public ClipboardWatcher(ClipboardHistory history)
    {
        _history = history;
        // Message-only window: receives WM_CLIPBOARDUPDATE, never shown.
        _source = new HwndSource(new HwndSourceParameters("Pulse.Clipboard") { ParentWindow = new nint(-3), WindowStyle = 0 });
        _source.AddHook(WndProc);
        _retry = new DispatcherTimer(TimeSpan.FromMilliseconds(60), DispatcherPriority.Background, (_, _) => TryRead(), _source.Dispatcher);
        _listening = AddClipboardFormatListener(_source.Handle);
        Log.Info(_listening ? "Clipboard history: listening" : $"Clipboard history: could not listen (error {Marshal.GetLastPInvokeError()})");
    }

    /// <summary>Puts a text from the history back on the clipboard (it moves to the top of the list).</summary>
    public bool SetText(string text)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            if (OpenClipboard(_source.Handle))
            {
                try
                {
                    EmptyClipboard();
                    // The clipboard takes ownership of a movable global block on success.
                    nint memory = GlobalAlloc(GMEM_MOVEABLE, (nuint)((text.Length + 1) * sizeof(char)));
                    if (memory == 0) return false;
                    nint data = GlobalLock(memory);
                    if (data == 0)
                    {
                        GlobalFree(memory);
                        return false;
                    }
                    var target = new Span<char>((void*)data, text.Length + 1);
                    text.AsSpan().CopyTo(target);
                    target[^1] = '\0';
                    GlobalUnlock(memory);
                    if (SetClipboardData(CF_UNICODETEXT, memory) != 0) return true;
                    Log.Warn($"Clipboard history: SetClipboardData failed (error {Marshal.GetLastPInvokeError()})");
                    GlobalFree(memory);
                    return false;
                }
                finally
                {
                    CloseClipboard();
                }
            }
            Thread.Sleep(20); // someone else has it open for a moment
        }
        Log.Warn("Clipboard history: the clipboard stayed busy; nothing copied");
        return false;
    }

    private nint WndProc(nint hwnd, int msg, nint wParam, nint lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            handled = true;
            _attempts = 0;
            TryRead();
        }
        return 0;
    }

    private void TryRead()
    {
        _retry.Stop();
        if (_history.Paused) return;
        // Cheap checks first: these need no OpenClipboard.
        if (!IsClipboardFormatAvailable(CF_UNICODETEXT)) return;
        if (IsClipboardFormatAvailable(ExcludeFormat) || IsClipboardFormatAvailable(ViewerIgnoreFormat))
        {
            Log.Debug("Clipboard history: a copy marked private was skipped");
            return;
        }

        if (!OpenClipboard(_source.Handle))
        {
            // The app that just copied may still hold the clipboard: try again shortly, without blocking.
            if (++_attempts < MaxOpenAttempts) _retry.Start();
            else Log.Debug("Clipboard history: clipboard busy, copy skipped");
            return;
        }

        string? text = null;
        try
        {
            if (HistoryFormat != 0 && IsClipboardFormatAvailable(HistoryFormat) && ReadDword(HistoryFormat) == 0)
            {
                Log.Debug("Clipboard history: a copy marked 'not for history' was skipped");
                return;
            }
            text = ReadText();
        }
        finally
        {
            CloseClipboard();
        }
        if (text is not null) _history.Add(text, DateTime.Now);
    }

    private static string? ReadText()
    {
        nint handle = GetClipboardData(CF_UNICODETEXT);
        if (handle == 0) return null;
        nint data = GlobalLock(handle);
        if (data == 0) return null;
        try
        {
            long bytes = (long)GlobalSize(handle);
            int maxChars = (int)Math.Min(bytes / 2, ClipboardHistory.MaxTextLength + 1);
            // Up to the terminating NUL, within the block.
            var span = new ReadOnlySpan<char>((void*)data, maxChars);
            int end = span.IndexOf('\0');
            return new string(end >= 0 ? span[..end] : span);
        }
        finally
        {
            GlobalUnlock(handle);
        }
    }

    private static uint? ReadDword(uint format)
    {
        nint handle = GetClipboardData(format);
        if (handle == 0) return null;
        nint data = GlobalLock(handle);
        if (data == 0) return null;
        try { return (long)GlobalSize(handle) >= 4 ? (uint)Marshal.ReadInt32(data) : null; }
        finally { GlobalUnlock(handle); }
    }

    public void Dispose()
    {
        _retry.Stop();
        if (_listening) RemoveClipboardFormatListener(_source.Handle);
        _listening = false;
        _source.Dispose();
    }

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AddClipboardFormatListener(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RemoveClipboardFormatListener(nint hwnd);

    [LibraryImport("user32.dll", EntryPoint = "RegisterClipboardFormatW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint RegisterClipboardFormat(string name);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool IsClipboardFormatAvailable(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenClipboard(nint hwnd);

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseClipboard();

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool EmptyClipboard();

    [LibraryImport("user32.dll")]
    private static partial nint GetClipboardData(uint format);

    [LibraryImport("user32.dll", SetLastError = true)]
    private static partial nint SetClipboardData(uint format, nint memory);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalAlloc(uint flags, nuint bytes);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalFree(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nint GlobalLock(nint handle);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GlobalUnlock(nint handle);

    [LibraryImport("kernel32.dll")]
    private static partial nuint GlobalSize(nint handle);
}
