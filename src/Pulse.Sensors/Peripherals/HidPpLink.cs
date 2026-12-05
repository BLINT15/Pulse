using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Pulse.Sensors.Interop;

namespace Pulse.Sensors.Peripherals;

/// <summary>
/// One HID collection, opened for overlapped I/O, with a read always pending: the driver keeps a
/// copy of every input report for each open handle, so other programs (G HUB) are not disturbed.
/// Buffers and OVERLAPPED blocks are native memory, so they stay put while the driver uses them.
/// Used by one thread only.
/// </summary>
internal sealed unsafe class HidChannel : IDisposable
{
    private readonly SafeFileHandle _handle;
    private readonly int _inLength;
    private readonly int _outLength;
    private readonly byte* _readBuffer;
    private readonly byte* _writeBuffer;
    private readonly byte* _requestBuffer;
    private readonly NativeOverlapped* _readOverlapped;
    private readonly NativeOverlapped* _writeOverlapped;
    private readonly ManualResetEvent _readDone = new(false);
    private readonly ManualResetEvent _writeDone = new(false);
    private bool _pending;
    private bool _disposed;

    public HidChannel(SafeFileHandle handle, int inLength, int outLength)
    {
        _handle = handle;
        _inLength = inLength;
        _outLength = outLength;
        _readBuffer = (byte*)NativeMemory.AllocZeroed((nuint)inLength);
        _writeBuffer = (byte*)NativeMemory.AllocZeroed((nuint)outLength);
        _requestBuffer = (byte*)NativeMemory.AllocZeroed((nuint)inLength);
        _readOverlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
        _writeOverlapped = (NativeOverlapped*)NativeMemory.AllocZeroed((nuint)sizeof(NativeOverlapped));
    }

    /// <summary>Set when a report has arrived (call <see cref="Next"/>).</summary>
    public WaitHandle ReadEvent => _readDone;

    public int OutputLength => _outLength;

    /// <summary>A read or write failed: the device is gone (unplugged) or no longer usable.</summary>
    public bool Broken { get; private set; }

    /// <summary>
    /// The next input report if one has arrived, else null; then a read is pending and
    /// <see cref="ReadEvent"/> is set when the next one comes.
    /// </summary>
    public byte[]? Next()
    {
        if (Broken || _disposed) return null;
        if (_pending)
        {
            if (!_readDone.WaitOne(0)) return null;
            _pending = false;
            if (!HidNative.GetOverlappedResult(_handle, _readOverlapped, out int done, false))
            {
                Broken = true;
                return null;
            }
            return new Span<byte>(_readBuffer, done).ToArray();
        }

        _readDone.Reset();
        *_readOverlapped = default;
        _readOverlapped->EventHandle = _readDone.SafeWaitHandle.DangerousGetHandle();
        int read;
        if (HidNative.ReadFile(_handle, _readBuffer, _inLength, &read, _readOverlapped))
            return new Span<byte>(_readBuffer, read).ToArray();
        if (Marshal.GetLastPInvokeError() != HidNative.ERROR_IO_PENDING)
        {
            Broken = true;
            return null;
        }
        _pending = true;
        return null;
    }

    /// <summary>Sends an output report (exactly <see cref="OutputLength"/> bytes); false when it did not go out in time.</summary>
    public bool Write(ReadOnlySpan<byte> report, int timeoutMs = 1000)
    {
        if (Broken || _disposed || report.Length != _outLength) return false;
        report.CopyTo(new Span<byte>(_writeBuffer, _outLength));
        _writeDone.Reset();
        *_writeOverlapped = default;
        _writeOverlapped->EventHandle = _writeDone.SafeWaitHandle.DangerousGetHandle();
        if (HidNative.WriteFile(_handle, _writeBuffer, _outLength, null, _writeOverlapped)) return true;
        if (Marshal.GetLastPInvokeError() != HidNative.ERROR_IO_PENDING)
        {
            Broken = true;
            return false;
        }
        if (!_writeDone.WaitOne(timeoutMs))
        {
            HidNative.CancelIoEx(_handle, _writeOverlapped);
            HidNative.GetOverlappedResult(_handle, _writeOverlapped, out _, true);
            return false;
        }
        return HidNative.GetOverlappedResult(_handle, _writeOverlapped, out _, false);
    }

    /// <summary>
    /// Asks the device for input report <paramref name="reportId"/> (GET_REPORT), for devices that
    /// answer only when asked; null when it did not come in time or the device is gone. Uses the
    /// write's OVERLAPPED block: the two never run at once (one thread).
    /// </summary>
    public byte[]? GetInputReport(byte reportId, int timeoutMs = 1000)
    {
        if (Broken || _disposed) return null;
        var buffer = new Span<byte>(_requestBuffer, _inLength);
        buffer.Clear();
        buffer[0] = reportId;
        _writeDone.Reset();
        *_writeOverlapped = default;
        _writeOverlapped->EventHandle = _writeDone.SafeWaitHandle.DangerousGetHandle();
        int got;
        if (!HidNative.DeviceIoControl(_handle, HidNative.IOCTL_HID_GET_INPUT_REPORT, _requestBuffer, _inLength, _requestBuffer, _inLength, &got, _writeOverlapped))
        {
            if (Marshal.GetLastPInvokeError() != HidNative.ERROR_IO_PENDING)
            {
                Broken = true;
                return null;
            }
            if (!_writeDone.WaitOne(timeoutMs))
            {
                HidNative.CancelIoEx(_handle, _writeOverlapped);
                HidNative.GetOverlappedResult(_handle, _writeOverlapped, out _, true);
                return null;
            }
            if (!HidNative.GetOverlappedResult(_handle, _writeOverlapped, out got, false))
            {
                Broken = true;
                return null;
            }
        }
        return buffer[..Math.Min(got, _inLength)].ToArray();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_pending)
        {
            // The driver must be done with the buffer before it is freed.
            HidNative.CancelIoEx(_handle, _readOverlapped);
            HidNative.GetOverlappedResult(_handle, _readOverlapped, out _, true);
            _pending = false;
        }
        _handle.Dispose();
        NativeMemory.Free(_readBuffer);
        NativeMemory.Free(_writeBuffer);
        NativeMemory.Free(_requestBuffer);
        NativeMemory.Free(_readOverlapped);
        NativeMemory.Free(_writeOverlapped);
        _readDone.Dispose();
        _writeDone.Dispose();
    }
}

/// <summary>
/// The HID++ collections of one USB interface (a receiver, or a device on its cable): the short
/// one (7-byte reports, if any) and the long one (20 bytes). Used by one thread only.
/// </summary>
internal sealed partial class HidPpLink : IDisposable
{
    private HidPpLink(string key, HidChannel? shortChannel, HidChannel longChannel)
    {
        Key = key;
        Short = shortChannel;
        Long = longChannel;
        Channels = shortChannel is null ? [longChannel] : [shortChannel, longChannel];
    }

    /// <summary>The interface, from its device path (<see cref="InterfaceKey"/>).</summary>
    public string Key { get; }

    public HidChannel? Short { get; }
    public HidChannel Long { get; }
    public IReadOnlyList<HidChannel> Channels { get; }

    /// <summary>A receiver (devices behind it on slots 1-6), a device itself (index 0xFF), or not known yet.</summary>
    public bool? IsReceiver { get; set; }

    public bool Broken => Channels.Any(c => c.Broken);

    /// <summary>The USB product id from the key, for the log ("1234").</summary>
    public string ProductId => ProductIdPattern().Match(Key) is { Success: true } m ? m.Groups[1].Value : "?";

    public bool Send(byte[] report)
    {
        var channel = report.Length == HidPp.ShortLength && Short is not null ? Short : Long;
        if (report.Length != channel.OutputLength) return false;
        return channel.Write(report);
    }

    public void Dispose()
    {
        foreach (var c in Channels) c.Dispose();
    }

    // ---- discovery --------------------------------------------------------------------------

    /// <summary>Device paths of present Logitech HID collections (USB vendor 046D, also over Bluetooth LE).</summary>
    public static List<string> LogitechPaths() =>
        HidNative.InterfacePaths(HidNative.HidInterface)
            .Where(p => p.Contains("vid_046d", StringComparison.OrdinalIgnoreCase) || p.Contains("vid&02046d", StringComparison.OrdinalIgnoreCase))
            .ToList();

    /// <summary>
    /// The interface a collection belongs to: the path without its collection number, so the
    /// short and long HID++ collections of one receiver get the same key.
    /// <c>\\?\HID#VID_046D&amp;PID_1234&amp;MI_02&amp;Col01#8&amp;abc123&amp;0&amp;0000#{guid}</c> →
    /// <c>VID_046D&amp;PID_1234&amp;MI_02#8&amp;ABC123&amp;0</c>.
    /// </summary>
    public static string InterfaceKey(string path)
    {
        var parts = path.Split('#');
        if (parts.Length < 3) return path.ToUpperInvariant();
        string hardware = CollectionPattern().Replace(parts[1], "");
        string instance = parts[2];
        int amp = instance.LastIndexOf('&');
        if (amp > 0) instance = instance[..amp];
        return (hardware + "#" + instance).ToUpperInvariant();
    }

    /// <summary>A HID++ collection: vendor usage page FF00 (USB) or FF43 (Bluetooth), 7- or 20-byte reports.</summary>
    public static bool IsHidPp(ushort usagePage, int inputLength, int outputLength) =>
        usagePage is 0xFF00 or 0xFF43 &&
        ((inputLength == HidPp.ShortLength && outputLength == HidPp.ShortLength) ||
         (inputLength == HidPp.LongLength && outputLength == HidPp.LongLength));

    /// <summary>
    /// Opens the HID++ collections of one interface; null when it has no long one (a webcam's
    /// vendor collection, say) or it cannot be opened.
    /// </summary>
    public static HidPpLink? Open(string key, IEnumerable<string> paths)
    {
        HidChannel? shortChannel = null, longChannel = null;
        foreach (var path in paths)
        {
            var handle = HidNative.CreateFile(path, HidNative.GENERIC_READ | HidNative.GENERIC_WRITE,
                HidNative.FILE_SHARE_READ_WRITE, 0, HidNative.OPEN_EXISTING, HidNative.FILE_FLAG_OVERLAPPED, 0);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                continue;
            }
            var caps = HidNative.Caps(handle);
            if (caps is not { } c || !IsHidPp(c.UsagePage, c.InputReportByteLength, c.OutputReportByteLength))
            {
                handle.Dispose();
                continue;
            }
            if (c.InputReportByteLength == HidPp.LongLength && longChannel is null)
                longChannel = new HidChannel(handle, c.InputReportByteLength, c.OutputReportByteLength);
            else if (c.InputReportByteLength == HidPp.ShortLength && shortChannel is null)
                shortChannel = new HidChannel(handle, c.InputReportByteLength, c.OutputReportByteLength);
            else
                handle.Dispose();
        }
        if (longChannel is null)
        {
            shortChannel?.Dispose();
            return null;
        }
        return new HidPpLink(key, shortChannel, longChannel);
    }

    [GeneratedRegex("&COL[0-9A-F]+", RegexOptions.IgnoreCase)]
    private static partial Regex CollectionPattern();

    [GeneratedRegex("PID[_&]([0-9A-F]{4})", RegexOptions.IgnoreCase)]
    private static partial Regex ProductIdPattern();
}
