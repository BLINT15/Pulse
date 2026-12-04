using Pulse.Core.Alerts;
using Pulse.Core.Settings;

namespace Pulse.Core.Tests;

public sealed class AlertEngineTests
{
    private static readonly AlertSettings Settings = new();
    private static TimeSpan S(double seconds) => TimeSpan.FromSeconds(seconds);

    [Fact]
    public void A_short_spike_does_not_fire()
    {
        var engine = new AlertEngine();
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(0)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(10)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 70, S(11)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(20)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(30)));
    }

    [Fact]
    public void Fires_once_after_staying_above_then_rearms_below_the_margin_after_the_cooldown()
    {
        var engine = new AlertEngine();
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 86, S(0)));
        var alert = engine.Evaluate(Settings, AlertKind.GpuTemperature, 87, S(15));
        Assert.NotNull(alert);
        Assert.Equal(87, alert.Value);
        Assert.Equal(85, alert.Threshold);
        Assert.Equal(S(15), alert.Above);
        Assert.True(engine.IsActive(AlertKind.GpuTemperature));

        // Still hot: no repeat.
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 88, S(16)));
        // Just under the threshold, within the 5 degree margin: still active.
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 82, S(17)));
        Assert.True(engine.IsActive(AlertKind.GpuTemperature));
        // Cooled down for real: re-armed.
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 79, S(20)));
        Assert.False(engine.IsActive(AlertKind.GpuTemperature));

        // Hot again for long, but within 10 minutes of the last alert: held back...
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(21)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(40)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(614)));
        // ...until the cooldown has passed, while still hot.
        Assert.NotNull(engine.Evaluate(Settings, AlertKind.GpuTemperature, 90, S(615)));
    }

    [Fact]
    public void Turned_off_rules_and_missing_values_never_fire()
    {
        var engine = new AlertEngine();
        var off = Settings with { Memory = Settings.Memory with { Enabled = false } };
        var allOff = Settings with { Enabled = false };
        for (int t = 0; t <= 60; t += 5)
        {
            Assert.Null(engine.Evaluate(off, AlertKind.Memory, 99, S(t)));
            Assert.Null(engine.Evaluate(allOff, AlertKind.GpuMemory, 99, S(t)));
            Assert.Null(engine.Evaluate(Settings, AlertKind.GpuTemperature, null, S(t)));
        }
    }

    [Fact]
    public void A_missing_value_restarts_the_wait()
    {
        var engine = new AlertEngine();
        Assert.Null(engine.Evaluate(Settings, AlertKind.Memory, 95, S(0)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.Memory, null, S(10)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.Memory, 95, S(14)));
        Assert.Null(engine.Evaluate(Settings, AlertKind.Memory, 95, S(28)));
        Assert.NotNull(engine.Evaluate(Settings, AlertKind.Memory, 95, S(29)));
    }

    [Fact]
    public void Thresholds_are_normalized()
    {
        var hand = new AlertSettings
        {
            GpuTemperature = new AlertRule { Threshold = 0 },     // a rule written without a threshold
            Memory = null!,
            GpuMemory = new AlertRule { Enabled = false, Threshold = double.NaN },
        }.Normalized();

        Assert.Equal(AlertSettings.DefaultGpuTemperature, hand.GpuTemperature.Threshold);
        Assert.Equal(AlertSettings.DefaultMemory, hand.Memory.Threshold);
        Assert.Equal(AlertSettings.DefaultGpuMemory, hand.GpuMemory.Threshold);
        Assert.False(hand.GpuMemory.Enabled);
        Assert.Equal(110, new AlertSettings { GpuTemperature = new AlertRule { Threshold = 500 } }.Normalized().GpuTemperature.Threshold);
    }
}
