using System.Diagnostics;
using Pulse.Core;
using Pulse.Core.Alerts;
using Pulse.Core.Settings;
using Pulse.Sensors;
using Pulse.Sensors.Model;

namespace Pulse.App.Services;

/// <summary>
/// Watches the sensor samples (on the sensor thread) and raises a notification when a value stays
/// above its threshold: GPU and CPU temperature, memory, video memory. See <see cref="AlertEngine"/>
/// for when an alert fires and when it may fire again.
/// </summary>
internal sealed class AlertService : IDisposable
{
    private readonly SensorService _sensors;
    private readonly Action<AlertEvent, string, string> _notify;
    private readonly AlertEngine _engine = new();
    private readonly long _origin = Stopwatch.GetTimestamp();
    private readonly object _lock = new();
    private AlertSettings _settings;

    /// <param name="notify">Called on the sensor thread with the alert, its title and text; must not block.</param>
    public AlertService(SensorService sensors, AlertSettings settings, Action<AlertEvent, string, string> notify)
    {
        _sensors = sensors;
        _notify = notify;
        _settings = settings;
        Apply();
        _sensors.SnapshotReady += OnSnapshot;
    }

    public void Configure(AlertSettings settings)
    {
        lock (_lock) _settings = settings;
        Apply();
    }

    /// <summary>The GPU temperature is only read continuously while its alert needs it.</summary>
    private void Apply()
    {
        var s = _settings;
        _sensors.KeepGpuDetails = s.Enabled && s.GpuTemperature.Enabled;
    }

    private TimeSpan Now => Stopwatch.GetElapsedTime(_origin);

    private void OnSnapshot(SensorSnapshot snapshot)
    {
        List<AlertEvent> fired = [];
        lock (_lock)
        {
            foreach (var kind in Enum.GetValues<AlertKind>())
            {
                if (_engine.Evaluate(_settings, kind, ValueOf(snapshot, kind), Now) is { } alert) fired.Add(alert);
            }
        }
        foreach (var alert in fired)
        {
            var (title, text) = Describe(alert, snapshot);
            Log.Warn($"Alert: {alert.Kind} {alert.Value:0.#} >= {alert.Threshold:0} for {alert.Above.TotalSeconds:0} s");
            _notify(alert, title, text);
        }
    }

    internal static double? ValueOf(SensorSnapshot s, AlertKind kind) => kind switch
    {
        AlertKind.GpuTemperature => s.Gpu?.TemperatureC,
        AlertKind.Memory => s.Memory?.UsedPercent,
        AlertKind.GpuMemory => s.Gpu is { DedicatedUsedBytes: { } used, DedicatedTotalBytes: { } total and > 0 } ? used * 100.0 / total : null,
        _ => null,
    };

    /// <summary>The notification's title and text, in Hungarian.</summary>
    internal static (string Title, string Text) Describe(AlertEvent alert, SensorSnapshot? s)
    {
        string later = $" Erről legfeljebb {AlertEngine.Cooldown.TotalMinutes:0} percenként jön újabb értesítés.";
        string seconds = $"{alert.Above.TotalSeconds:0} másodperce";
        return alert.Kind switch
        {
            AlertKind.GpuTemperature => ($"Forró a videókártya: {alert.Value:0} °C",
                $"{seconds} {alert.Threshold:0} °C fölött van.{later}"),
            AlertKind.Memory => ($"Fogy a memória: {alert.Value:0}%",
                $"{seconds} {alert.Threshold:0}% fölött van" +
                (s?.Memory is { } m ? $" ({Format.Bytes(m.UsedBytes)} / {Format.Bytes(m.TotalBytes)})" : "") +
                $". A rendszerpanelen látod, mi használja.{later}"),
            AlertKind.GpuMemory => ($"Megtelt a videómemória: {alert.Value:0}%",
                $"{seconds} {alert.Threshold:0}% fölött van" +
                (s?.Gpu is { DedicatedUsedBytes: { } u, DedicatedTotalBytes: { } t } ? $" ({Format.Bytes(u)} / {Format.Bytes(t)})" : "") +
                $". Ilyenkor a játékok akadozhatnak.{later}"),
            _ => (alert.Kind.ToString(), ""),
        };
    }

    public string Describe()
    {
        lock (_lock)
        {
            var latest = _sensors.Latest;
            string values = latest is null ? "no sample yet" : string.Join(", ", Enum.GetValues<AlertKind>().Select(k =>
                $"{k}={(ValueOf(latest, k) is { } v ? v.ToString("0.#") : "-")}"));
            return $"alerts {(_settings.Enabled ? "on" : "off")}; values: {values}{Environment.NewLine}{_engine.Describe(_settings, Now)}";
        }
    }

    public void Dispose()
    {
        _sensors.SnapshotReady -= OnSnapshot;
        _sensors.KeepGpuDetails = false;
    }
}
