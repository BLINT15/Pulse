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
    private readonly FaultRateLimiter _unattributed = new();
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
                e.Handled = true; // never let the taskbar thread die
                bool dealtWith = false;
                try { dealtWith = FaultHandler?.Invoke(e.Exception) == true; }
                catch (Exception ex) { Log.Error("Taskbar UI thread fault handler failed", ex); }
                if (!dealtWith) _unattributed.Report(e.Exception);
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

    /// <summary>
    /// Called on this thread with every exception nothing else caught; returns true when it
    /// found the widget at fault and dealt with it. Anything else is logged (rate-limited).
    /// </summary>
    public Func<Exception, bool>? FaultHandler { get; set; }

    /// <summary>Raised (on this thread) when exceptions nobody could attribute keep coming.</summary>
    public event Action? FaultStorm
    {
        add => _unattributed.Storm += value;
        remove => _unattributed.Storm -= value;
    }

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

/// <summary>
/// Logs unattributed exceptions without flooding the log (a render bug throws every frame) and
/// raises <see cref="Storm"/> when they keep coming, at most once a minute, so the owner can
/// recreate every widget.
/// </summary>
internal sealed class FaultRateLimiter
{
    private const int LoggedPerMinute = 5;
    private const int StormPerMinute = 30;
    private DateTime _windowStart;
    private int _count;
    private bool _stormRaised;

    public event Action? Storm;

    public void Report(Exception exception)
    {
        var now = DateTime.UtcNow;
        if (now - _windowStart >= TimeSpan.FromMinutes(1))
        {
            if (_count > LoggedPerMinute) Log.Warn($"{_count - LoggedPerMinute} more unhandled exception(s) on the taskbar UI thread were not logged");
            _windowStart = now;
            _count = 0;
            _stormRaised = false;
        }
        _count++;
        if (_count <= LoggedPerMinute) Log.Error("Unhandled exception on taskbar UI thread", exception);
        if (_count >= StormPerMinute && !_stormRaised)
        {
            _stormRaised = true;
            Storm?.Invoke();
        }
    }
}
