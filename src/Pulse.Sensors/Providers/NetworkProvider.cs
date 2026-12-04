using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Text.RegularExpressions;

namespace Pulse.Sensors.Providers;

/// <summary>Turns ever-growing byte counters into per-second rates; tolerates counter resets.</summary>
internal sealed class RateCounter
{
    private readonly Dictionary<string, long> _last = new(StringComparer.Ordinal);

    /// <summary>Returns the bytes added since the previous call for this key (0 the first time or after a reset).</summary>
    public long Delta(string key, long value)
    {
        long delta = _last.TryGetValue(key, out var previous) && value >= previous ? value - previous : 0;
        _last[key] = value;
        return delta;
    }

    public void Forget(IEnumerable<string> keepKeys)
    {
        var keep = keepKeys.ToHashSet(StringComparer.Ordinal);
        foreach (var key in _last.Keys.Where(k => !keep.Contains(k)).ToList()) _last.Remove(key);
    }
}

/// <summary>Sum of physical network adapters (virtual switches, VPN taps and loopback are skipped).</summary>
internal sealed partial class NetworkProvider : IDisposable
{
    private static readonly string[] VirtualMarkers =
        ["virtual", "hyper-v", "vethernet", "vpn", "tap-", "tap ", "wan miniport", "bluetooth", "pseudo", "loopback", "npcap", "wfp"];

    private static readonly TimeSpan RefreshInterval = TimeSpan.FromMinutes(1);

    private readonly RateCounter _rx = new();
    private readonly RateCounter _tx = new();
    private NetworkInterface[] _interfaces = [];
    private long _refreshedAt;
    private long _lastSample;
    private volatile bool _dirty = true;

    public NetworkProvider()
    {
        NetworkChange.NetworkAddressChanged += OnChanged;
        NetworkChange.NetworkAvailabilityChanged += OnChanged;
    }

    public string Summary { get; private set; } = "";

    public Model.NetworkReading? Read()
    {
        if (_dirty || Stopwatch.GetElapsedTime(_refreshedAt) > RefreshInterval) Refresh();

        long now = Stopwatch.GetTimestamp();
        double seconds = _lastSample == 0 ? 0 : Stopwatch.GetElapsedTime(_lastSample, now).TotalSeconds;
        _lastSample = now;

        long rx = 0, tx = 0;
        foreach (var ni in _interfaces)
        {
            try
            {
                var stats = ni.GetIPStatistics();
                rx += _rx.Delta(ni.Id, stats.BytesReceived);
                tx += _tx.Delta(ni.Id, stats.BytesSent);
            }
            catch (NetworkInformationException)
            {
                _dirty = true; // adapter vanished
            }
        }

        if (seconds <= 0) return new Model.NetworkReading(0, 0, Summary);
        return new Model.NetworkReading(rx / seconds, tx / seconds, Summary);
    }

    private void Refresh()
    {
        _dirty = false;
        _refreshedAt = Stopwatch.GetTimestamp();
        try
        {
            var all = NetworkInterface.GetAllNetworkInterfaces();
            var names = all.Select(i => i.Name).ToArray();
            _interfaces = all.Where(i => IsPhysical(i) && !IsFilterInstance(i.Name, names)).ToArray();
        }
        catch (NetworkInformationException)
        {
            _interfaces = [];
        }
        Summary = _interfaces.Length == 0 ? "nincs aktív hálózat" : string.Join(", ", _interfaces.Select(i => i.Name));
        _rx.Forget(_interfaces.Select(i => i.Id));
        _tx.Forget(_interfaces.Select(i => i.Id));
    }

    internal static bool IsPhysical(NetworkInterface ni)
    {
        if (ni.OperationalStatus != OperationalStatus.Up) return false;
        if (ni.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel or NetworkInterfaceType.Unknown) return false;
        return !LooksVirtual(ni.Description) && !LooksVirtual(ni.Name);
    }

    /// <summary>
    /// .NET (Core) also enumerates NDIS lightweight-filter instances bound to an adapter, e.g.
    /// "Ethernet-QoS Packet Scheduler-0000". They report the same byte counters as the adapter
    /// itself, so counting them would double the traffic. Recognized by the "-NNNN" suffix and
    /// by starting with another interface's name followed by a dash.
    /// </summary>
    internal static bool IsFilterInstance(string name, IReadOnlyList<string> allNames)
    {
        if (!FilterInstanceName().IsMatch(name)) return false;
        foreach (var other in allNames)
            if (other.Length + 1 < name.Length && name.StartsWith(other, StringComparison.Ordinal) && name[other.Length] == '-')
                return true;
        return false;
    }

    [GeneratedRegex(@"^.+-.+-\d{4}$", RegexOptions.CultureInvariant)]
    private static partial Regex FilterInstanceName();

    internal static bool LooksVirtual(string text)
    {
        foreach (var marker in VirtualMarkers)
            if (text.Contains(marker, StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    private void OnChanged(object? sender, EventArgs e) => _dirty = true;

    public void Dispose()
    {
        NetworkChange.NetworkAddressChanged -= OnChanged;
        NetworkChange.NetworkAvailabilityChanged -= OnChanged;
    }
}
