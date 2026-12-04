using System.Windows.Threading;
using Pulse.Core;

namespace Pulse.Taskbar.Hosting;

/// <summary>
/// Dedicated STA thread that owns every window embedded into a taskbar.
///
/// Why: a child window inside Explorer's taskbar shares (attaches) its input queue with
/// Explorer's UI thread. If the thread owning our child window stops pumping messages, the
/// taskbar stops reacting to input too. Keeping these windows on their own thread, away from
/// the settings UI and all background work, means only render-and-forget code runs here.
/// </summary>
public sealed class TaskbarUiThread : IDisposable
{
    private readonly Thread _thread;
    private Dispatcher? _dispatcher;

    public TaskbarUiThread()
    {
        using var ready = new ManualResetEventSlim(false);
        _thread = new Thread(() =>
        {
            _dispatcher = Dispatcher.CurrentDispatcher;
            SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext(_dispatcher));
            _dispatcher.UnhandledException += (_, e) =>
            {
                Log.Error("Unhandled exception on taskbar UI thread", e.Exception);
                e.Handled = true; // never let the taskbar thread die
            };
            ready.Set();
            Dispatcher.Run();
        })
        {
            Name = "Pulse.TaskbarUI",
            IsBackground = true,
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        ready.Wait();
    }

    public Dispatcher Dispatcher => _dispatcher!;

    public bool IsCurrentThread => Thread.CurrentThread == _thread;

    /// <summary>Fire-and-forget. Other threads must never block waiting for this thread.</summary>
    public void Post(Action action, DispatcherPriority priority = DispatcherPriority.Normal) =>
        Dispatcher.BeginInvoke(action, priority);

    /// <summary>Blocks the caller for at most <paramref name="timeout"/>. Only for shutdown.</summary>
    public bool TryInvoke(Action action, TimeSpan timeout)
    {
        try
        {
            var op = Dispatcher.BeginInvoke(action);
            return op.Wait(timeout) == DispatcherOperationStatus.Completed;
        }
        catch (Exception ex)
        {
            Log.Error("TryInvoke on taskbar UI thread failed", ex);
            return false;
        }
    }

    public void Dispose()
    {
        if (_dispatcher is null) return;
        _dispatcher.BeginInvokeShutdown(DispatcherPriority.Send);
        _thread.Join(TimeSpan.FromSeconds(2));
    }
}
