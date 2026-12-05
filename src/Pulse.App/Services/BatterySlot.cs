using System.Windows.Threading;
using Pulse.Core;
using Pulse.Sensors.Peripherals;
using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Flyouts;
using Pulse.Widgets.Peripherals;
using Pulse.Widgets.Taskbar;

namespace Pulse.App.Services;

/// <summary>
/// One battery widget and its device (mouse, headset), main UI thread unless noted. The device
/// is only read while its widget is enabled: turned off, its receiver is closed and nothing is
/// asked of it. The widget joins the taskbars once the device has answered, so without such a
/// device nothing shows.
/// </summary>
internal sealed class BatterySlot : IDisposable
{
    private readonly Func<IBatteryDevice> _create;
    private readonly Dispatcher _dispatcher;
    private readonly Action<string> _rebuild;
    private readonly FlyoutController<BatteryFlyout> _flyouts;
    private bool _known;

    /// <param name="rebuild">Rebuilds the taskbar widgets (the reason goes to the log).</param>
    public BatterySlot(BatteryLook look, Func<IBatteryDevice> create, Dispatcher dispatcher, Action<string> rebuild)
    {
        Look = look;
        _create = create;
        _dispatcher = dispatcher;
        _rebuild = rebuild;
        // Opened only next to a widget, which exists only while there is a device.
        _flyouts = new FlyoutController<BatteryFlyout>(() => new BatteryFlyout(Device!, look));
    }

    public BatteryLook Look { get; }

    /// <summary>Null while the widget is turned off.</summary>
    public IBatteryDevice? Device { get; private set; }

    private string Name => Look.LogName + " battery";

    /// <summary>Watcher thread: the widget of one taskbar, once the device has answered.</summary>
    public ModuleDefinition? Module() =>
        Device is { State.Known: true } device
            ? BatteryWidget.Definition(device, Look, a => _dispatcher.BeginInvoke(() => Toggle(a)))
            : null;

    public void Apply(bool enabled)
    {
        if (enabled && Device is null)
        {
            var device = Device = _create();
            device.Changed += OnChanged;
            device.Start();
        }
        else if (!enabled && Device is { } device)
        {
            _flyouts.Hide();
            device.Changed -= OnChanged;
            device.Dispose();
            Device = null;
            _known = false;
            Log.Info($"{Name}: turned off");
        }
    }

    public void Toggle(WidgetActivation activation)
    {
        if (Device is not null) _flyouts.Toggle(activation);
    }

    public void ShowAt(RectPx anchor, TaskbarEdge edge)
    {
        if (Device is not null) _flyouts.ShowAt(anchor, edge);
    }

    public void Hide() => _flyouts.Hide();

    /// <summary>Any thread: the first reading adds the widget; after that it redraws itself.</summary>
    private void OnChanged(BatteryState state)
    {
        if (!state.Known) return;
        _dispatcher.BeginInvoke(() =>
        {
            if (_known || Device?.State.Known != true) return;
            _known = true;
            Log.Info($"{Name}: {state.Name} found, widget added");
            _rebuild($"{Name.ToLowerInvariant()} found");
        });
    }

    /// <summary>
    /// Control pipe (any thread): the state; "refresh": read it now; "test &lt;percent&gt; [asleep]
    /// [charging] [estimated]": a made-up value to check the looks ("test off": the real one).
    /// </summary>
    public string Command(string arg)
    {
        string id = Look.Id;
        if (Device is not { } device) return $"{id}: off (settings)";
        var words = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length == 0) return device.Describe();
        switch (words[0])
        {
            case "refresh":
                device.Refresh();
                return "reading now; " + device.Describe();
            case "test" when words.Length >= 2 && words[1] == "off":
                device.SetTest(null);
                return "test value removed; " + device.Describe();
            case "test" when words.Length >= 2 && int.TryParse(words[1], out int percent) && percent is >= 0 and <= 100:
                bool asleep = words.Contains("asleep");
                var real = device.State;
                var charge = words.Contains("charging") ? ChargeState.Charging : real.Battery?.Charge ?? ChargeState.Discharging;
                device.SetTest(new BatteryState
                {
                    Online = !asleep,
                    Name = real.Name ?? "Teszt",
                    Battery = new BatteryReading(percent, words.Contains("estimated"), charge),
                    ReadAt = asleep ? DateTime.Now.AddMinutes(-42) : DateTime.Now,
                    Direct = real.Direct,
                });
                return device.Describe();
            default:
                return $"usage: {id} [refresh | test <0-100> [asleep] [charging] [estimated] | test off]";
        }
    }

    public void Dispose()
    {
        _flyouts.Hide();
        Device?.Dispose();
        Device = null;
    }
}
