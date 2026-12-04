using System.Windows.Media;
using Pulse.Core;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Hosting;

/// <summary>
/// All widget windows on one taskbar. Methods run on the taskbar UI thread only;
/// <see cref="IsBroken"/> and <see cref="Requests"/> may be read from any thread.
/// A widget that throws while being created or updated is removed and reported; the others stay.
/// </summary>
internal sealed class TaskbarHost : IDisposable
{
    /// <summary>How often the separators look at the taskbar's theme again (when nothing else moves).</summary>
    private static readonly TimeSpan SeparatorColorCheck = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, (WidgetWindow Window, IWidgetView View, WidgetFrame Frame)> _widgets = new();
    private readonly IReadOnlyList<ModuleDefinition> _modules;
    private readonly Func<Color> _separatorColor;
    private DateTime _separatorColorAt;
    private readonly Func<string, bool> _isAvailable;
    private readonly Action<string, Exception> _onFault;
    private volatile bool _broken;
    private bool _disposing;
    private string? _faultNextApply;

    /// <param name="isAvailable">False for a module paused or turned off after faults: it is not shown.</param>
    /// <param name="onFault">Called (on this thread) when a widget throws; the widget is already removed.</param>
    /// <param name="separatorColor">The separators' color (taskbar UI thread); null: a light gray.</param>
    public TaskbarHost(nint taskbarHwnd, WidgetContext context, IReadOnlyList<ModuleDefinition> modules,
                       Func<string, bool> isAvailable, Action<string, Exception> onFault, Func<Color>? separatorColor = null)
    {
        _separatorColor = separatorColor ?? (() => Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF));
        TaskbarHwnd = taskbarHwnd;
        Context = context;
        _modules = modules;
        _isAvailable = isAvailable;
        _onFault = onFault;
        Requests = modules.Select(m => m.Request).ToList();
    }

    /// <summary>The live widgets' view types, to tell which widget an exception came from.</summary>
    public IEnumerable<(string Id, Type ViewType)> Views => _widgets.Select(w => (w.Key, w.Value.View.GetType()));

    public IReadOnlyList<ModuleRequest> Requests { get; }

    public nint TaskbarHwnd { get; }
    public WidgetContext Context { get; }

    /// <summary>A widget window was destroyed behind our back (usually Explorer died).</summary>
    public bool IsBroken => _broken;

    public void Apply(TaskbarLayoutResult layout, double scale, TaskbarEdge edge)
    {
        if (_disposing || _broken) return;

        var color = SeparatorColor();
        foreach (var placement in layout.Placements)
        {
            // A layout posted before a fault may still name a module that is paused now.
            if (!_isAvailable(placement.Id))
            {
                RemoveWidget(placement.Id);
                continue;
            }

            bool visible = placement.Level != SizeLevel.Hidden;
            try
            {
                if (!_widgets.TryGetValue(placement.Id, out var widget))
                {
                    if (!visible) continue;
                    widget = Create(placement.Id);
                }

                if (_faultNextApply == placement.Id)
                {
                    _faultNextApply = null;
                    throw new InjectedFaultException(placement.Id, "apply");
                }
                widget.View.Apply(new WidgetState(placement.Level, scale, edge, placement.Rect));
                widget.Frame.Place(placement, scale, edge, color);
                widget.Window.Place(placement.Window, visible);
            }
            catch (Exception ex)
            {
                RemoveWidget(placement.Id);
                _onFault(placement.Id, ex);
            }
        }
    }

    private (WidgetWindow Window, IWidgetView View, WidgetFrame Frame) Create(string id)
    {
        var definition = _modules.First(m => m.Request.Id == id);
        var view = definition.CreateView(Context);
        try
        {
            var frame = new WidgetFrame(view.Element);
            var window = new WidgetWindow(TaskbarHwnd, id, frame);
            window.Destroyed += OnWindowDestroyed;
            _widgets[id] = (window, view, frame);
            Log.Info($"Widget '{id}' created on taskbar #{Context.TaskbarIndex} ({Context.MonitorName}): {window.Describe()}");
            return (window, view, frame);
        }
        catch
        {
            (view as IDisposable)?.Dispose();
            throw;
        }
    }

    /// <summary>Takes a widget off this taskbar right away (after a fault). False if it was not there.</summary>
    public bool RemoveWidget(string id)
    {
        if (_faultNextApply == id) _faultNextApply = null; // a test fault is one fault, not one per taskbar
        if (!_widgets.Remove(id, out var widget)) return false;
        try { (widget.View as IDisposable)?.Dispose(); }
        catch (Exception ex) { Log.Error($"Disposing widget '{id}' failed", ex); }
        try
        {
            widget.Window.Destroyed -= OnWindowDestroyed; // our own doing, not Explorer's
            widget.Window.Dispose();
        }
        catch (Exception ex) { Log.Error($"Destroying the window of widget '{id}' failed", ex); }
        Log.Info($"Widget '{id}' removed from taskbar #{Context.TaskbarIndex}");
        return true;
    }

    /// <summary>Test: the widget's next layout update throws.</summary>
    public void InjectApplyFault(string id)
    {
        if (_widgets.ContainsKey(id)) _faultNextApply = id;
    }

    /// <summary>Test: makes the widget's window throw while rendering, every frame, like a real bug would.</summary>
    public bool InjectRenderFault(string id)
    {
        if (!_widgets.TryGetValue(id, out var widget)) return false;
        widget.Window.ReplaceContent(new FaultingElement(id));
        return true;
    }

    public int EnsureOnTop()
    {
        if (_disposing || _broken) return 0;
        int fixedCount = 0;
        foreach (var (window, _, _) in _widgets.Values)
        {
            if (window.EnsureOnTop()) fixedCount++;
        }
        RefreshSeparators();
        if (fixedCount > 0) Log.Info($"Z-order restored for {fixedCount} widget(s) on taskbar #{Context.TaskbarIndex}");
        return fixedCount;
    }

    /// <summary>The taskbar switched between light and dark: the separators follow within a few seconds.</summary>
    private void RefreshSeparators()
    {
        var now = DateTime.UtcNow;
        if (now - _separatorColorAt < SeparatorColorCheck) return;
        var color = SeparatorColor();
        foreach (var (_, _, frame) in _widgets.Values)
        {
            if (frame.SetColor(color)) frame.InvalidateVisual();
        }
    }

    private Color SeparatorColor()
    {
        _separatorColorAt = DateTime.UtcNow;
        try { return _separatorColor(); }
        catch (Exception ex)
        {
            Log.Warn($"Separator color: {ex.Message}");
            return Color.FromArgb(0x40, 0x80, 0x80, 0x80);
        }
    }

    private void OnWindowDestroyed(WidgetWindow window)
    {
        if (_disposing) return;
        _broken = true;
        Log.Warn($"Widget window on taskbar #{Context.TaskbarIndex} was destroyed externally (Explorer restart?)");
    }

    public void Dispose()
    {
        _disposing = true;
        foreach (var (window, view, _) in _widgets.Values)
        {
            try
            {
                (view as IDisposable)?.Dispose();
                window.Dispose();
            }
            catch (Exception ex) { Log.Error("Disposing widget window failed", ex); }
        }
        _widgets.Clear();
    }
}
