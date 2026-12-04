using Pulse.Core;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Hosting;

/// <summary>
/// All widget windows on one taskbar. Methods run on the taskbar UI thread only;
/// <see cref="IsBroken"/> may be read from any thread.
/// </summary>
internal sealed class TaskbarHost : IDisposable
{
    private readonly Dictionary<string, (WidgetWindow Window, IWidgetView View)> _widgets = new();
    private readonly IReadOnlyList<ModuleDefinition> _modules;
    private volatile bool _broken;
    private bool _disposing;

    public TaskbarHost(nint taskbarHwnd, WidgetContext context, IReadOnlyList<ModuleDefinition> modules)
    {
        TaskbarHwnd = taskbarHwnd;
        Context = context;
        _modules = modules;
        Requests = modules.Select(m => m.Request).ToList();
    }

    public IReadOnlyList<ModuleRequest> Requests { get; }

    public nint TaskbarHwnd { get; }
    public WidgetContext Context { get; }

    /// <summary>A widget window was destroyed behind our back (usually Explorer died).</summary>
    public bool IsBroken => _broken;

    public void Apply(TaskbarLayoutResult layout, double scale, TaskbarEdge edge)
    {
        if (_disposing || _broken) return;

        foreach (var placement in layout.Placements)
        {
            bool visible = placement.Level != SizeLevel.Hidden;
            if (!_widgets.TryGetValue(placement.Id, out var widget))
            {
                if (!visible) continue;
                var definition = _modules.First(m => m.Request.Id == placement.Id);
                var view = definition.CreateView(Context);
                var window = new WidgetWindow(TaskbarHwnd, placement.Id, view.Element);
                window.Destroyed += OnWindowDestroyed;
                widget = (window, view);
                _widgets[placement.Id] = widget;
                Log.Info($"Widget '{placement.Id}' created on taskbar #{Context.TaskbarIndex} ({Context.MonitorName}): {window.Describe()}");
            }

            widget.View.Apply(new WidgetState(placement.Level, scale, edge, placement.Rect));
            widget.Window.Place(placement.Rect, visible);
        }
    }

    public int EnsureOnTop()
    {
        if (_disposing || _broken) return 0;
        int fixedCount = 0;
        foreach (var (window, _) in _widgets.Values)
        {
            if (window.EnsureOnTop()) fixedCount++;
        }
        if (fixedCount > 0) Log.Info($"Z-order restored for {fixedCount} widget(s) on taskbar #{Context.TaskbarIndex}");
        return fixedCount;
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
        foreach (var (window, view) in _widgets.Values)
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
