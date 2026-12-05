namespace Pulse.Sensors.Peripherals;

/// <summary>How worrying a battery level is: yellow below 20%, red below 10%.</summary>
public enum BatteryLevel { Normal, Low, Critical }

/// <summary>What is known about a wireless device's battery (mouse, headset). Immutable.</summary>
public sealed record BatteryState
{
    public static BatteryState None { get; } = new();

    /// <summary>The device answers now; false: asleep, switched off or out of reach (the values are the last ones).</summary>
    public bool Online { get; init; }

    /// <summary>The device's own name, e.g. "MX Master 3S" or "Maxwell".</summary>
    public string? Name { get; init; }

    public BatteryReading? Battery { get; init; }

    /// <summary>When the battery was last read (local time).</summary>
    public DateTime? ReadAt { get; init; }

    /// <summary>On its own cable (or Bluetooth), not through a receiver.</summary>
    public bool Direct { get; init; }

    /// <summary>A battery reading exists: the widget can show something.</summary>
    public bool Known => Battery is not null;

    public BatteryLevel Level => Battery is { } b ? LevelOf(b.Percent) : BatteryLevel.Normal;

    public static BatteryLevel LevelOf(int percent) => percent < 10 ? BatteryLevel.Critical : percent < 20 ? BatteryLevel.Low : BatteryLevel.Normal;
}

/// <summary>A wireless device whose battery Pulse reads on a thread of its own.</summary>
public interface IBatteryDevice : IDisposable
{
    /// <summary>The state to show: a test value while there is one, else the real one.</summary>
    BatteryState State { get; }

    /// <summary>Raised on the device's thread (or the caller's, for a test value) when the state changes.</summary>
    event Action<BatteryState>? Changed;

    void Start();

    /// <summary>Read the battery now (the panel's button, the control pipe).</summary>
    void Refresh();

    /// <summary>A made-up state to check the looks (control pipe); null: back to the real one.</summary>
    void SetTest(BatteryState? state);

    /// <summary>One line for the control pipe.</summary>
    string Describe();
}
