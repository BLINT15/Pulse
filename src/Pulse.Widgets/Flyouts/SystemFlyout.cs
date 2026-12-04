using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Sensors;
using Pulse.Sensors.Fps;
using Pulse.Sensors.Model;
using Pulse.Widgets.Controls;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// Detailed system panel that opens from the System widget. Subscribes to sensors (and turns on
/// process sampling) only while visible.
/// </summary>
public sealed class SystemFlyout : FlyoutWindow
{
    public const double FlyoutWidth = 380;
    private const int HistorySeconds = 60;
    private const int ProcessRows = 5; // fixed, so the flyout height does not jump when data arrives

    private readonly SensorService _sensors;
    private readonly FrameRateMonitor? _frames;
    private readonly Action _openDeveloperWindow;
    private readonly Action _exit;
    private readonly float[] _cpuHistory = new float[HistorySeconds];
    private readonly float[] _gpuHistory = new float[HistorySeconds];
    private readonly float[] _ramHistory = new float[HistorySeconds];
    private readonly float[] _rxHistory = new float[HistorySeconds];
    private readonly float[] _txHistory = new float[HistorySeconds];

    private IDisposable? _processDemand;
    private SensorSnapshot? _pending;
    private int _renderScheduled;
    private FrameRateReading? _pendingFrames;
    private int _framesScheduled;

    // Content (rebuilt when the theme changes).
    private Border _root = null!;
    private TextBlock _uptime = null!, _cpuValue = null!, _cpuFreq = null!, _cpuSplit = null!, _cpuName = null!;
    private TextBlock _fpsValue = null!, _fpsApp = null!, _fpsFrameTime = null!, _fpsLow = null!;
    private Border _fpsCard = null!;
    private TextBlock _gpuValue = null!, _gpuRight = null!, _gpuEngine = null!, _gpuName = null!, _gpuDetails = null!;
    private TextBlock _ramValue = null!, _ramRight = null!, _ramDetails = null!;
    private TextBlock _netValue = null!, _netDetails = null!, _diskDetails = null!;
    private Sparkline _cpuSpark = null!, _gpuSpark = null!, _ramSpark = null!, _netSpark = null!;
    private CoreGrid _cores = null!;
    private StackPanel _topCpu = null!, _topRam = null!;

    /// <param name="frames">Frame rate of the app in front; its card shows only while there is a reading.</param>
    public SystemFlyout(SensorService sensors, FrameRateMonitor? frames, Action openDeveloperWindow, Action exit)
        : base("System", "Pulse – rendszer", FlyoutWidth)
    {
        _sensors = sensors;
        _frames = frames;
        _openDeveloperWindow = openDeveloperWindow;
        _exit = exit;
        Content = BuildContent();
    }

    protected override void BeforeShow()
    {
        if (_sensors.Latest is { } latest) Render(latest);
        // The window is sized once, when it opens: the frame rate card is there or not for its lifetime.
        _fpsCard.Visibility = _frames?.Latest is null ? Visibility.Collapsed : Visibility.Visible;
        RenderFrames(_frames?.Latest);
    }

    protected override void StartUpdates()
    {
        _processDemand ??= _sensors.RequestProcesses();
        _sensors.SnapshotReady += OnSnapshot;
        if (_frames is not null) _frames.Updated += OnFrames;
    }

    protected override void StopUpdates()
    {
        if (_frames is not null) _frames.Updated -= OnFrames;
        _sensors.SnapshotReady -= OnSnapshot;
        _processDemand?.Dispose();
        _processDemand = null;
    }

    private void OnSnapshot(SensorSnapshot snapshot)
    {
        Volatile.Write(ref _pending, snapshot);
        if (Interlocked.Exchange(ref _renderScheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _renderScheduled, 0);
                if (Volatile.Read(ref _pending) is { } s) Render(s);
            }, DispatcherPriority.Normal);
    }

    private void OnFrames(FrameRateReading? reading)
    {
        Volatile.Write(ref _pendingFrames, reading);
        if (Interlocked.Exchange(ref _framesScheduled, 1) == 0)
            Dispatcher.BeginInvoke(() =>
            {
                Interlocked.Exchange(ref _framesScheduled, 0);
                RenderFrames(Volatile.Read(ref _pendingFrames));
            }, DispatcherPriority.Normal);
    }

    // ---- rendering -------------------------------------------------------------------------

    private void RenderFrames(FrameRateReading? r)
    {
        if (_fpsCard.Visibility != Visibility.Visible) return;
        if (r is null)
        {
            _fpsValue.Text = "–";
            _fpsFrameTime.Text = "";
            _fpsLow.Text = "nincs új képkocka";
            return;
        }
        _fpsApp.Text = r.ProcessName;
        _fpsValue.Text = $"{r.Fps:0} FPS";
        _fpsFrameTime.Text = $"{Format.Number(r.FrameTimeMs, 1)} ms";
        _fpsLow.Text = (r.OnePercentLowFps is { } low ? $"1% low {low:0} · " : "") + (r.Api == "DxgKrnl" ? "Vulkan/OpenGL/egyéb" : r.Api);
    }

    private void Render(SensorSnapshot s)
    {
        _uptime.Text = "Üzemidő: " + Format.Uptime(s.Uptime);

        if (s.Cpu is { } c)
        {
            _cpuValue.Text = Format.Percent(c.TotalPercent);
            _cpuFreq.Text = c.FrequencyMHz is { } f ? Format.Number(f / 1000, 2) + " GHz" : "";
            _cpuSplit.Text = c.PerformanceCoresPercent is { } p && c.EfficiencyCoresPercent is { } e
                ? $"P-magok {Format.Percent(p)} · E-magok {Format.Percent(e)}"
                : "";
            _cores.SetData(_sensors.Machine.Cores, c.PerLogicalPercent);
        }
        _sensors.CpuHistory.CopyLatest(_cpuHistory);
        _cpuSpark.SetValues(_cpuHistory);

        if (s.Gpu is { } g)
        {
            _gpuValue.Text = Format.Percent(g.UtilizationPercent);
            _gpuName.Text = g.Name;
            _gpuRight.Text = string.Join(" · ", new[]
            {
                g.TemperatureC is { } t ? $"{t:0} °C" : null,
                g.PowerPercent is { } power ? $"TDP {power:0}%" : null,
            }.Where(x => x is not null));
            _gpuEngine.Text = g.BusiestEngine is { } engine ? "legterheltebb: " + EngineName(engine) : "";
            _gpuDetails.Text = string.Join(" · ", new[]
            {
                g.DedicatedUsedBytes is { } used ? $"VRAM {Format.Bytes(used)}" + (g.DedicatedTotalBytes is { } total ? $" / {Format.Bytes(total)}" : "") : null,
                g.CoreClockMHz is { } clock ? $"{clock:0} MHz" : null,
                g.FanRpm is { } fan ? (fan > 0 ? $"ventilátor {fan:0} rpm" : "ventilátor áll") : null,
            }.Where(x => x is not null));
        }
        _sensors.GpuHistory.CopyLatest(_gpuHistory);
        _gpuSpark.SetValues(_gpuHistory);

        if (s.Memory is { } m)
        {
            _ramValue.Text = Format.Percent(m.UsedPercent);
            _ramRight.Text = $"{Format.Bytes(m.UsedBytes)} / {Format.Bytes(m.TotalBytes)}";
            _ramDetails.Text = $"Lefoglalt {Format.Bytes(m.CommitBytes)} / {Format.Bytes(m.CommitLimitBytes)} · gyorsítótár {Format.Bytes(m.CacheBytes)}";
        }
        _sensors.MemoryHistory.CopyLatest(_ramHistory);
        _ramSpark.SetValues(_ramHistory);

        if (s.Network is { } n)
        {
            _netValue.Text = $"↓ {Format.Rate(n.ReceiveBytesPerSec)}   ↑ {Format.Rate(n.SendBytesPerSec)}";
            _netDetails.Text = n.AdapterSummary;
        }
        _sensors.NetReceiveHistory.CopyLatest(_rxHistory);
        _sensors.NetSendHistory.CopyLatest(_txHistory);
        _netSpark.SetValues(_rxHistory, _txHistory);

        if (s.Disk is { } d)
            _diskDetails.Text = $"Lemez: olvasás {Format.Rate(d.ReadBytesPerSec)} · írás {Format.Rate(d.WriteBytesPerSec)} · aktív {Format.Percent(d.ActivePercent)}";

        if (s.Processes is { } procs)
        {
            FillProcesses(_topCpu, procs.TopCpu, p => p.CpuPercent >= 0.05 ? Format.Number(p.CpuPercent, 1) + "%" : "0%");
            FillProcesses(_topRam, procs.TopMemory, p => Format.Bytes(p.PrivateWorkingSetBytes));
        }
    }

    private static void FillProcesses(StackPanel panel, IReadOnlyList<ProcessUsage> items, Func<ProcessUsage, string> value)
    {
        for (int i = 0; i < panel.Children.Count; i++)
        {
            var row = (Grid)panel.Children[i];
            var name = (TextBlock)row.Children[0];
            var val = (TextBlock)row.Children[1];
            if (i < items.Count)
            {
                var p = items[i];
                name.Text = p.Count > 1 ? $"{p.Name} ({p.Count})" : p.Name;
                val.Text = value(p);
            }
            else
            {
                name.Text = "";
                val.Text = "";
            }
        }
    }

    private static string EngineName(string engine) => engine switch
    {
        "3D" => "3D",
        "Copy" => "másolás",
        "VideoDecode" => "videódekódolás",
        "VideoEncode" => "videókódolás",
        "VideoProcessing" => "videófeldolgozás",
        _ when engine.StartsWith("Compute", StringComparison.Ordinal) => "számítás",
        _ => engine,
    };

    // ---- content ---------------------------------------------------------------------------

    private Border BuildContent()
    {
        var stack = new StackPanel();

        // Header
        var header = new Grid { Margin = new Thickness(2, 0, 2, 12) };
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.Children.Add(Text("Rendszerhasználat", 16, FontWeights.SemiBold, Palette.Foreground, DisplayFont));
        _uptime = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _uptime.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_uptime, 1);
        header.Children.Add(_uptime);
        stack.Children.Add(header);

        // Frame rate of the app in front (a game), while there is one.
        _fpsValue = BigValue();
        _fpsApp = Text("", 13, FontWeights.SemiBold, Palette.Foreground);
        _fpsApp.TextTrimming = TextTrimming.CharacterEllipsis;
        _fpsApp.MaxWidth = 200;
        _fpsFrameTime = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _fpsLow = Small("");
        _fpsCard = Card(TitleRow("Képkockasebesség", _fpsValue, _fpsApp, _fpsFrameTime), _fpsLow);
        _fpsCard.Visibility = Visibility.Collapsed;
        stack.Children.Add(_fpsCard);

        // CPU
        _cpuValue = BigValue();
        _cpuFreq = Text("", 13, FontWeights.SemiBold, Palette.Foreground);
        _cpuSplit = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _cpuName = Small($"{_sensors.Machine.CpuName} · {_sensors.Machine.PerformanceCores}P + {_sensors.Machine.EfficiencyCores}E mag, {_sensors.Machine.LogicalProcessors} szál");
        _cpuSpark = Spark(Palette.Normal);
        _cores = new CoreGrid { Palette = Palette, Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(Card(TitleRow("Processzor", _cpuValue, _cpuFreq, _cpuSplit), _cpuName, _cpuSpark, _cores));

        // GPU
        _gpuValue = BigValue();
        _gpuRight = Text("", 13, FontWeights.SemiBold, Palette.Foreground);
        _gpuEngine = Text("", 12, FontWeights.Normal, Palette.Secondary);
        _gpuName = Small(_sensors.Machine.GpuName ?? "GPU");
        _gpuSpark = Spark(Palette.Normal);
        _gpuDetails = Small("");
        _gpuDetails.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(Card(TitleRow("Videokártya", _gpuValue, _gpuRight, _gpuEngine), _gpuName, _gpuSpark, _gpuDetails));

        // Memory
        _ramValue = BigValue();
        _ramRight = Text("", 13, FontWeights.SemiBold, Palette.Foreground);
        _ramSpark = Spark(Palette.Normal);
        _ramDetails = Small("");
        _ramDetails.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(Card(TitleRow("Memória", _ramValue, _ramRight, null), _ramSpark, _ramDetails));

        // Network + disk
        _netValue = Text("", 15, FontWeights.SemiBold, Palette.Foreground, DisplayFont);
        _netSpark = Spark(Palette.Normal);
        _netSpark.SecondaryStroke = Palette.Send;
        _netSpark.FixedMax = null;
        _netDetails = Small("");
        _diskDetails = Small("");
        _diskDetails.Margin = new Thickness(0, 6, 0, 0);
        var netLabel = Text("Hálózat", 12, FontWeights.Normal, Palette.Secondary);
        stack.Children.Add(Card(netLabel, _netValue, _netSpark, _netDetails, _diskDetails));

        // Processes
        var procs = new Grid();
        procs.ColumnDefinitions.Add(new ColumnDefinition());
        procs.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(14) });
        procs.ColumnDefinitions.Add(new ColumnDefinition());
        _topCpu = new StackPanel();
        _topRam = new StackPanel();
        for (int i = 0; i < ProcessRows; i++)
        {
            _topCpu.Children.Add(ProcessRow(i == 0 ? "…" : ""));
            _topRam.Children.Add(ProcessRow(""));
        }
        procs.Children.Add(ProcessColumn("Legtöbb CPU", _topCpu, 0));
        procs.Children.Add(ProcessColumn("Legtöbb memória", _topRam, 2));
        stack.Children.Add(Card(procs));

        // Footer
        var footer = new Grid { Margin = new Thickness(0, 4, 0, 0) };
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.ColumnDefinitions.Add(new ColumnDefinition());
        footer.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        footer.Children.Add(FlyoutButton("Feladatkezelő", OpenTaskManager));
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(FlyoutButton("Fejlesztői ablak", () => { HideFlyout(); _openDeveloperWindow(); }));
        right.Children.Add(FlyoutButton("Kilépés", () => { HideFlyout(); _exit(); }, new Thickness(6, 0, 0, 0)));
        Grid.SetColumn(right, 2);
        footer.Children.Add(right);
        stack.Children.Add(footer);

        _root = new Border { Padding = new Thickness(14, 14, 14, 12), Child = stack };
        TextOptions.SetTextFormattingMode(_root, TextFormattingMode.Ideal);
        return _root;
    }

    private Grid TitleRow(string label, TextBlock value, TextBlock rightTop, TextBlock? rightBottom)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var left = new StackPanel();
        left.Children.Add(Text(label, 12, FontWeights.Normal, Palette.Secondary));
        left.Children.Add(value);
        grid.Children.Add(left);
        var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 4) };
        rightTop.HorizontalAlignment = HorizontalAlignment.Right;
        right.Children.Add(rightTop);
        if (rightBottom is not null)
        {
            rightBottom.HorizontalAlignment = HorizontalAlignment.Right;
            right.Children.Add(rightBottom);
        }
        Grid.SetColumn(right, 1);
        grid.Children.Add(right);
        return grid;
    }

    private StackPanel ProcessColumn(string title, StackPanel rows, int column)
    {
        var panel = new StackPanel();
        var header = Text(title, 12, FontWeights.SemiBold, Palette.Secondary);
        header.Margin = new Thickness(0, 0, 0, 4);
        panel.Children.Add(header);
        panel.Children.Add(rows);
        Grid.SetColumn(panel, column);
        return panel;
    }

    private Grid ProcessRow(string placeholder)
    {
        var grid = new Grid { Margin = new Thickness(0, 1, 0, 1) };
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        // A non-empty placeholder measure keeps empty rows at full line height.
        var name = Text(placeholder, 12.5, FontWeights.Normal, Palette.Foreground);
        name.MinHeight = 17;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var value = Text("", 12.5, FontWeights.SemiBold, Palette.Foreground);
        value.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(value, 1);
        grid.Children.Add(name);
        grid.Children.Add(value);
        return grid;
    }

    private TextBlock BigValue() => Text("–", 26, FontWeights.SemiBold, Palette.Foreground, DisplayFont);

    private Sparkline Spark(Brush stroke) => new()
    {
        Height = 40,
        Margin = new Thickness(0, 8, 0, 0),
        Stroke = stroke,
        GridBrush = Palette.Track,
    };

    private void OpenTaskManager()
    {
        HideFlyout();
        try
        {
            Process.Start(new ProcessStartInfo("taskmgr.exe") { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Log.Warn($"Could not start Task Manager: {ex.Message}");
        }
    }
}
