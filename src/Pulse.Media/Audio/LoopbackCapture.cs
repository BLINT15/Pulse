using System.Runtime.InteropServices;

namespace Pulse.Media.Audio;

/// <summary>
/// WASAPI shared-mode loopback capture of one render device ("what you hear"). Polled from
/// the visualizer thread; every COM call happens there. Throws COMException on failure.
/// </summary>
internal sealed class LoopbackCapture : IDisposable
{
    private const long BufferDuration = 2_000_000; // 200 ms in 100 ns units

    private readonly IMMDevice _device;
    private readonly IAudioClient _client;
    private readonly IAudioCaptureClient _capture;
    private float[] _mono = new float[4800];
    private bool _started;

    private LoopbackCapture(IMMDevice device, IAudioClient client, IAudioCaptureClient capture, AudioFormat format, string id, string name)
    {
        _device = device;
        _client = client;
        _capture = capture;
        Format = format;
        DeviceId = id;
        DeviceName = name;
    }

    public AudioFormat Format { get; }

    public string DeviceId { get; }

    public string DeviceName { get; }

    /// <summary>Opens the default render device. Returns null when there is none.</summary>
    public static LoopbackCapture? OpenDefault(IMMDeviceEnumerator enumerator)
    {
        int hr = enumerator.GetDefaultAudioEndpoint(EDataFlow.Render, ERole.Console, out var device);
        if (hr == Wasapi.E_NOTFOUND) return null;
        Marshal.ThrowExceptionForHR(hr);

        IAudioClient? client = null;
        nint mixFormat = 0;
        try
        {
            device.GetId(out var id);
            string name = Wasapi.FriendlyName(device);
            var iid = Wasapi.IID_IAudioClient;
            device.Activate(ref iid, Wasapi.CLSCTX_ALL, 0, out var clientObject);
            client = (IAudioClient)clientObject;

            client.GetMixFormat(out mixFormat);
            int size = 18 + Marshal.ReadInt16(mixFormat, 16); // WAVEFORMATEX + cbSize extra bytes
            var bytes = new byte[size];
            Marshal.Copy(mixFormat, bytes, 0, size);
            var format = AudioFormat.Parse(bytes)
                ?? throw new NotSupportedException($"unsupported mix format (tag 0x{bytes[0] | bytes[1] << 8:X4}, {bytes[14]} bit)");

            client.Initialize(Wasapi.AUDCLNT_SHAREMODE_SHARED, Wasapi.AUDCLNT_STREAMFLAGS_LOOPBACK, BufferDuration, 0, mixFormat, 0);
            var captureIid = Wasapi.IID_IAudioCaptureClient;
            client.GetService(ref captureIid, out var captureObject);

            var capture = new LoopbackCapture(device, client, (IAudioCaptureClient)captureObject, format, id, name);
            client.Start();
            capture._started = true;
            return capture;
        }
        catch
        {
            if (client is not null) Marshal.ReleaseComObject(client);
            Marshal.ReleaseComObject(device);
            throw;
        }
        finally
        {
            if (mixFormat != 0) Marshal.FreeCoTaskMem(mixFormat);
        }
    }

    /// <summary>Moves everything captured since the last call into <paramref name="ring"/>. Returns the frame count.</summary>
    public int Drain(SampleRing ring)
    {
        int total = 0;
        while (true)
        {
            int hr = _capture.GetNextPacketSize(out uint packet);
            Marshal.ThrowExceptionForHR(hr);
            if (packet == 0) return total;

            hr = _capture.GetBuffer(out nint data, out uint frames, out uint flags, out _, out _);
            if (hr == Wasapi.AUDCLNT_S_BUFFER_EMPTY) return total;
            Marshal.ThrowExceptionForHR(hr);
            try
            {
                int n = (int)frames;
                if ((flags & Wasapi.AUDCLNT_BUFFERFLAGS_SILENT) != 0 || data == 0)
                {
                    ring.WriteSilence(n);
                }
                else
                {
                    if (_mono.Length < n) _mono = new float[n];
                    unsafe
                    {
                        var bytes = new ReadOnlySpan<byte>((void*)data, n * Format.BlockAlign);
                        Format.ToMono(bytes, n, _mono);
                    }
                    ring.Write(_mono.AsSpan(0, n));
                }
                total += n;
            }
            finally
            {
                _capture.ReleaseBuffer(frames);
            }
        }
    }

    public void Dispose()
    {
        try
        {
            if (_started) _client.Stop();
        }
        catch
        {
            // The device may already be gone; releasing is all that matters.
        }
        Marshal.ReleaseComObject(_capture);
        Marshal.ReleaseComObject(_client);
        Marshal.ReleaseComObject(_device);
    }
}
