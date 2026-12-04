using System.Windows;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar.Hosting;

/// <summary>Which taskbar a widget instance lives on.</summary>
public sealed record WidgetContext(int TaskbarIndex, bool IsPrimary, string MonitorName);

/// <summary>Current placement of a widget instance; pushed on every layout change.</summary>
public sealed record WidgetState(SizeLevel Level, double Scale, TaskbarEdge Edge, RectPx Rect);

/// <summary>
/// The visual for one module on one taskbar. Created and used ONLY on the taskbar UI thread,
/// so implementations must stay light: no I/O, no waiting, no locks shared with other threads.
/// </summary>
public interface IWidgetView
{
    FrameworkElement Element { get; }
    void Apply(WidgetState state);
}

/// <param name="CreateView">Factory invoked on the taskbar UI thread.</param>
public sealed record ModuleDefinition(ModuleRequest Request, Func<WidgetContext, IWidgetView> CreateView);
