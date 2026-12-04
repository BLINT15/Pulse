using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Sensors;
using Pulse.Sensors.Model;
using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Layout;
using Pulse.Widgets.Controls;
using Pulse.Widgets.Theme;

namespace Pulse.Widgets.Flyouts;

/// <summary>
/// Detailed system panel that opens above the taskbar widget. Main UI thread. Single use: it is
/// closed (not hidden) when dismissed, so its render buffers and caches are released; see
/// <see cref="SystemFlyoutController"/>. Subscribes to sensors (and turns on process sampling)
/// only while visible.
/// </summary>
public sealed partial class SystemFlyout : Window
{
    public const double FlyoutWidth = 380;
    private const int HistorySeconds = 60;
    private const int ProcessRows = 5; // fixed, so the flyout height does not jump when data arrives

    private static readonly FontFamily TextFont = new("Segoe UI Variable Text, Segoe UI");
    private static readonly FontFamily DisplayFont = new("Segoe UI Variable Display, Segoe UI");

    private readonly SensorService _sensors;
    private readonly Action _openDeveloperWindow;
    private readonly Action _exit;
    private readonly float[] _cpuHistory = new float[HistorySeconds];
    private readonly float[] _gpuHistory = new float[HistorySeconds];
    private readonly float[] _ramHistory = new float[HistorySeconds];
    private readonly float[] _rxHistory = new float[HistorySeconds];
    private readonly float[] _txHistory = new float[HistorySeconds];

    private Palette _palette;
    private bool _backdrop;
    private IDisposable? _processDemand;
    private SensorSnapshot? _pending;
    private int _renderScheduled;
    private bool _closing;

    // Content (rebuilt when the theme changes).
    private Border _root = null!;
    private TextBlock _uptime = null!, _cpuValue = null!, _cpuFreq = null!, _cpuSplit = null!, _cpuName = null!;
    private TextBlock _gpuValue = null!, _gpuRight = null!, _gpuEngine = null!, _gpuName = null!, _gpuDetails = null!;
    private TextBlock _ramValue = null!, _ramRight = null!, _ramDetails = null!;
    private TextBlock _netValue = null!, _netDetails = null!, _diskDetails = null!;
    private Sparkline _cpuSpark = null!, _gpuSpark = null!, _ramSpark = null!, _netSpark = null!;
    private CoreGrid _cores = null!;
    private StackPanel _topCpu = null!, _topRam = null!;

    public SystemFlyout(SensorService sensors, Action openDeveloperWindow, Action exit)
    {
        _sensors = sensors;
        _openDeveloperWindow = openDeveloperWindow;
        _exit = exit;
        _palette = Palette.ForApps();

        Title = "Pulse – rendszer";
        WindowStyle = WindowStyle.ToolWindow; // keeps it out of Alt+Tab
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.Manual;
        Width = FlyoutWidth;
        Height = 600;
        Background = Brushes.Transparent;
        UseLayoutRounding = true;
        WindowChrome.SetWindowChrome(this, new WindowChrome
        {
            CaptionHeight = 0,
            GlassFrameThickness = new Thickness(-1),
            ResizeBorderThickness = new Thickness(0),
            UseAeroCaptionButtons = false,
        });

        Content = BuildContent();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            // No system menu means DWM draws no caption buttons on the extended glass frame.
            SetWindowLongPtr(hwnd, GWL_STYLE, GetWindowLongPtr(hwnd, GWL_STYLE) & ~WS_SYSMENU);
            _backdrop = Backdrop.Apply(hwnd, dark: !_palette.IsLight);
            if (!_backdrop) Background = _palette.SolidFlyoutBackground;
            Log.Info($"System flyout created (acrylic backdrop: {_backdrop})");
        };
        Deactivated += (_, _) => HideFlyout();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape) HideFlyout();
        };
        IsVisibleChanged += (_, _) => OnVisibilityChanged();
        Closed += (_, _) => StopUpdates();
    }

    public void ShowAt(RectPx anchor, TaskbarEdge edge)
    {
        var area = MonitorAreas.FromRect(anchor);
        var hwnd = new WindowInteropHelper(this).EnsureHandle();

        // Move onto the target monitor first so WPF switches to that monitor's DPI...
        SetWindowPos(hwnd, 0, area.WorkArea.Left + 16, area.WorkArea.Top + 16, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
        if (_sensors.Latest is { } latest) Render(latest);

        // ...then size to content and place it in physical pixels.
        _root.Measure(new Size(FlyoutWidth, double.PositiveInfinity));
        double heightDip = Math.Ceiling(_root.DesiredSize.Height);
        int widthPx = (int)Math.Round(FlyoutWidth * area.Scale);
        int heightPx = (int)Math.Round(heightDip * area.Scale);
        var rect = FlyoutPlacement.Compute(anchor, edge, area.WorkArea, widthPx, heightPx, (int)Math.Round(12 * area.Scale));
        Width = rect.Width / area.Scale;
        Height = rect.Height / area.Scale;
        SetWindowPos(hwnd, HWND_TOPMOST, rect.Left, rect.Top, rect.Width, rect.Height, SWP_NOACTIVATE);

        Show();
        Activate();
        Log.Info($"System flyout opened at {rect} on {area.Name} ({area.Dpi} dpi), active={IsActive}");
    }

    /// <summary>Dismiss the flyout. Closing is deferred: this may run inside Deactivated.</summary>
    public void HideFlyout()
    {
        if (_closing) return;
        _closing = true;
        Dispatcher.BeginInvoke(Close, DispatcherPriority.Normal);
    }

    private void OnVisibilityChanged()
    {
        if (IsVisible && !_closing)
        {
            _processDemand ??= _sensors.RequestProcesses();
            _sensors.SnapshotReady -= OnSnapshot; // never twice
            _sensors.SnapshotReady += OnSnapshot;
        }
        else
        {
            StopUpdates();
        }
    }

    private void StopUpdates()
    {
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

    // ---- rendering -------------------------------------------------------------------------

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
                g.PowerWatts is { } w ? $"{Format.Number(w)} W" : null,
            }.Where(x => x is not null));
            _gpuEngine.Text = g.BusiestEngine is { } engine ? "legterheltebb: " + EngineName(engine) : "";
            _gpuDetails.Text = string.Join(" · ", new[]
            {
                g.DedicatedUsedBytes is { } used ? $"VRAM {Format.Bytes(used)}" + (g.DedicatedTotalBytes is { } total ? $" / {Format.Bytes(total)}" : "") : null,
                g.CoreClockMHz is { } clock ? $"{clock:0} MHz" : null,
                g.FanPercent is { } fan ? $"ventilátor {fan:0}%" : null,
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
        header.Children.Add(Text("Rendszerhasználat", 16, FontWeights.SemiBold, _palette.Foreground, DisplayFont));
        _uptime = Text("", 12, FontWeights.Normal, _palette.Secondary);
        _uptime.VerticalAlignment = VerticalAlignment.Bottom;
        Grid.SetColumn(_uptime, 1);
        header.Children.Add(_uptime);
        stack.Children.Add(header);

        // CPU
        _cpuValue = BigValue();
        _cpuFreq = Text("", 13, FontWeights.SemiBold, _palette.Foreground);
        _cpuSplit = Text("", 12, FontWeights.Normal, _palette.Secondary);
        _cpuName = Small($"{_sensors.Machine.CpuName} · {_sensors.Machine.PerformanceCores}P + {_sensors.Machine.EfficiencyCores}E mag, {_sensors.Machine.LogicalProcessors} szál");
        _cpuSpark = Spark(_palette.Normal);
        _cores = new CoreGrid { Palette = _palette, Margin = new Thickness(0, 8, 0, 0) };
        stack.Children.Add(Card(TitleRow("Processzor", _cpuValue, _cpuFreq, _cpuSplit), _cpuName, _cpuSpark, _cores));

        // GPU
        _gpuValue = BigValue();
        _gpuRight = Text("", 13, FontWeights.SemiBold, _palette.Foreground);
        _gpuEngine = Text("", 12, FontWeights.Normal, _palette.Secondary);
        _gpuName = Small(_sensors.Machine.GpuName ?? "GPU");
        _gpuSpark = Spark(_palette.Normal);
        _gpuDetails = Small("");
        _gpuDetails.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(Card(TitleRow("Videokártya", _gpuValue, _gpuRight, _gpuEngine), _gpuName, _gpuSpark, _gpuDetails));

        // Memory
        _ramValue = BigValue();
        _ramRight = Text("", 13, FontWeights.SemiBold, _palette.Foreground);
        _ramSpark = Spark(_palette.Normal);
        _ramDetails = Small("");
        _ramDetails.Margin = new Thickness(0, 6, 0, 0);
        stack.Children.Add(Card(TitleRow("Memória", _ramValue, _ramRight, null), _ramSpark, _ramDetails));

        // Network + disk
        _netValue = Text("", 15, FontWeights.SemiBold, _palette.Foreground, DisplayFont);
        _netSpark = Spark(_palette.Normal);
        _netSpark.SecondaryStroke = _palette.Send;
        _netSpark.FixedMax = null;
        _netDetails = Small("");
        _diskDetails = Small("");
        _diskDetails.Margin = new Thickness(0, 6, 0, 0);
        var netLabel = Text("Hálózat", 12, FontWeights.Normal, _palette.Secondary);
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
        footer.Children.Add(Button("Feladatkezelő", OpenTaskManager));
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        right.Children.Add(Button("Fejlesztői ablak", () => { HideFlyout(); _openDeveloperWindow(); }));
        right.Children.Add(Button("Kilépés", () => { HideFlyout(); _exit(); }, new Thickness(6, 0, 0, 0)));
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
        left.Children.Add(Text(label, 12, FontWeights.Normal, _palette.Secondary));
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

    private Border Card(params UIElement[] children)
    {
        var panel = new StackPanel();
        foreach (var child in children) panel.Children.Add(child);
        return new Border
        {
            CornerRadius = new CornerRadius(8),
            Background = _palette.CardBackground,
            BorderBrush = _palette.CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 10, 12, 12),
            Margin = new Thickness(0, 0, 0, 8),
            Child = panel,
        };
    }

    private StackPanel ProcessColumn(string title, StackPanel rows, int column)
    {
        var panel = new StackPanel();
        var header = Text(title, 12, FontWeights.SemiBold, _palette.Secondary);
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
        var name = Text(placeholder, 12.5, FontWeights.Normal, _palette.Foreground);
        name.MinHeight = 17;
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        var value = Text("", 12.5, FontWeights.SemiBold, _palette.Foreground);
        value.Margin = new Thickness(6, 0, 0, 0);
        Grid.SetColumn(value, 1);
        grid.Children.Add(name);
        grid.Children.Add(value);
        return grid;
    }

    private Border Button(string text, Action onClick, Thickness? margin = null)
    {
        var border = new Border
        {
            CornerRadius = new CornerRadius(4),
            Background = _palette.CardBackground,
            BorderBrush = _palette.CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 5, 10, 6),
            Margin = margin ?? new Thickness(0),
            Cursor = Cursors.Hand,
            Child = Text(text, 12.5, FontWeights.Normal, _palette.Foreground),
        };
        border.MouseEnter += (_, _) => border.Background = _palette.Hover;
        border.MouseLeave += (_, _) => border.Background = _palette.CardBackground;
        border.MouseLeftButtonUp += (_, e) =>
        {
            e.Handled = true;
            onClick();
        };
        return border;
    }

    private TextBlock BigValue() => Text("–", 26, FontWeights.SemiBold, _palette.Foreground, DisplayFont);

    private TextBlock Small(string text)
    {
        var t = Text(text, 11.5, FontWeights.Normal, _palette.Secondary);
        t.TextTrimming = TextTrimming.CharacterEllipsis;
        return t;
    }

    private Sparkline Spark(Brush stroke) => new()
    {
        Height = 40,
        Margin = new Thickness(0, 8, 0, 0),
        Stroke = stroke,
        GridBrush = _palette.Track,
    };

    private static TextBlock Text(string text, double size, FontWeight weight, Brush brush, FontFamily? font = null) => new()
    {
        Text = text,
        FontSize = size,
        FontWeight = weight,
        Foreground = brush,
        FontFamily = font ?? TextFont,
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

    // ---- interop ---------------------------------------------------------------------------

    private const int GWL_STYLE = -16;
    private const nint WS_SYSMENU = 0x00080000;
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
