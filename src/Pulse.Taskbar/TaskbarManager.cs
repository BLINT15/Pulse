using System.Diagnostics;
using System.Text;
using System.Windows.Media;
using System.Windows.Threading;
using Pulse.Core;
using Pulse.Taskbar.Discovery;
using Pulse.Taskbar.Hosting;
using Pulse.Taskbar.Layout;

namespace Pulse.Taskbar;

/// <summary>Snapshot of one taskbar for status displays.</summary>
public sealed record TaskbarStatus(int Index, TaskbarInfo Info, ProbeResult? Probe, TaskbarLayoutResult? Layout, bool HostBroken);

/// <summary>
/// Finds taskbars, measures them, computes layouts and tells the taskbar UI thread where to put
/// widgets. All the slow or blocking work (window enumeration, UI Automation) happens on the
/// watcher thread or the thread pool; the UI thread only receives fire-and-forget posts.
/// </summary>
public sealed class TaskbarManager : IDisposable
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan ProbeInterval = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan RelaxedTickInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan RelaxedProbeInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan ProbeBudget = TimeSpan.FromMilliseconds(1200);
    private static readonly TimeSpan Debounce = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan FallbackGrace = TimeSpan.FromSeconds(10);

    private volatile Func<TaskbarInfo, IReadOnlyList<ModuleDefinition>> _modulesFor;
    private volatile LayoutOptions _layoutOptions = LayoutOptions.Default;
    private readonly Dictionary<nint, State> _states = new();
    private readonly List<TaskbarHost> _uiHosts = new(); // taskbar UI thread only
    private readonly AutoResetEvent _signal = new(false);
    private readonly Thread _watcher;
    private volatile bool _stop;
    private volatile bool _relaxed;
    private int _rebuildRequested;
    private int _reprobeRequested;
    private int _reapplyRequested;
    private volatile string _reason = string.Empty;
    private volatile IReadOnlyList<TaskbarStatus> _status = [];

    private long _ticks;
    private long _probes;
    private long _probeTimeouts;
    private double _probeMsTotal;
    private double _lastTickMs;

    public TaskbarManager(IReadOnlyList<ModuleDefinition> modules) : this(_ => modules) { }

    /// <param name="modulesFor">The widgets for one taskbar (settings: which widgets, which side, which monitors).
    /// Called on the watcher thread whenever a taskbar's widgets are (re)created.</param>
    public TaskbarManager(Func<TaskbarInfo, IReadOnlyList<ModuleDefinition>> modulesFor)
    {
        _modulesFor = modulesFor;
        Ui = new TaskbarUiThread { FaultHandler = OnUiThreadFault };
        Ui.FaultStorm += () => RequestRebuild("repeated unattributed errors on the taskbar UI thread");
        _watcher = new Thread(WatchLoop) { Name = "Pulse.TaskbarWatcher", IsBackground = true };
    }

    public TaskbarUiThread Ui { get; }

    /// <summary>
    /// Game mode: look for taskbar changes every 3 s instead of every second, and measure the
    /// taskbar content every 10 s instead of 2. Display changes and Explorer restarts still
    /// react at once (they signal the watcher).
    /// </summary>
    public bool Relaxed
    {
        get => _relaxed;
        set => _relaxed = value;
    }

    /// <summary>
    /// Spacing of the widgets (separators or not). Takes effect at the next layout; set it before
    /// <see cref="Configure"/> so the rebuilt widgets start with it.
    /// </summary>
    public LayoutOptions LayoutOptions
    {
        get => _layoutOptions;
        set => _layoutOptions = value ?? LayoutOptions.Default;
    }

    /// <summary>The separators' color, asked on the taskbar UI thread (it follows the taskbar's theme).</summary>
    public Func<Color>? SeparatorColor { get; set; }

    /// <summary>Which widgets failed, which are paused and which are off.</summary>
    public ModuleHealth Health { get; } = new();

    /// <summary>
    /// A widget failed and was taken off every taskbar (raised on the taskbar UI thread; marshal
    /// before touching other UI). It comes back after <see cref="FaultDecision.RestartAfter"/>,
    /// or stays off when <see cref="FaultDecision.Disabled"/>.
    /// </summary>
    public event Action<FaultDecision, Exception>? ModuleFaulted;

    public IReadOnlyList<TaskbarStatus> Status => _status;

    /// <summary>Raised on the watcher thread after every tick.</summary>
    public event Action<IReadOnlyList<TaskbarStatus>>? StatusChanged;

    public void Start() => _watcher.Start();

    /// <summary>Throw away every widget window and start over (Explorer restart, display change).</summary>
    public void RequestRebuild(string reason)
    {
        _reason = reason;
        Interlocked.Exchange(ref _rebuildRequested, 1);
        _signal.Set();
    }

    /// <summary>Use a new set of widgets per taskbar: every widget window is recreated.</summary>
    /// Faults are forgotten: the change may be the user's fix or retry.
    public void Configure(Func<TaskbarInfo, IReadOnlyList<ModuleDefinition>> modulesFor, string reason)
    {
        _modulesFor = modulesFor;
        Health.Reset();
        RequestRebuild(reason);
    }

    /// <summary>
    /// Test hook for fault isolation: makes a widget fail. "post": an exception from a callback on
    /// the taskbar UI thread (like a failing update handler); "render": its window throws while
    /// rendering, every frame; "apply": its next layout update throws.
    /// </summary>
    public string InjectFault(string moduleId, string kind)
    {
        switch (kind)
        {
            case "post":
                Ui.Post(() => throw new InjectedFaultException(moduleId, kind));
                return $"posted a throwing callback for '{moduleId}'";
            case "render":
                Ui.Post(() =>
                {
                    int count = _uiHosts.Count(h => h.InjectRenderFault(moduleId));
                    Log.Warn($"FAULT TEST: '{moduleId}' set to throw while rendering on {count} taskbar(s)");
                });
                return $"'{moduleId}' will throw while rendering";
            case "apply":
                Ui.Post(() =>
                {
                    foreach (var host in _uiHosts) host.InjectApplyFault(moduleId);
                    Interlocked.Exchange(ref _reapplyRequested, 1);
                    _signal.Set();
                });
                return $"the next layout update of '{moduleId}' will throw";
            default:
                return "usage: fault <widget id> post|render|apply";
        }
    }

    /// <summary>Measure the taskbars again right away (settings change, work area change).</summary>
    public void RequestReprobe(string reason)
    {
        _reason = reason;
        Interlocked.Exchange(ref _reprobeRequested, 1);
        _signal.Set();
    }

    /// <summary>Test hook: blocks the taskbar UI thread to see what a hung widget does to Explorer.</summary>
    public void FreezeUiThread(TimeSpan duration) => Ui.Post(() =>
    {
        Log.Warn($"FREEZE TEST: blocking the taskbar UI thread for {duration.TotalSeconds:0} s");
        Thread.Sleep(duration);
        Log.Warn("FREEZE TEST: taskbar UI thread released");
    });

    public string DescribeStatus()
    {
        var sb = new StringBuilder();
        long probes = Interlocked.Read(ref _probes);
        sb.AppendLine($"ticks={Interlocked.Read(ref _ticks)} lastTick={_lastTickMs:0.0} ms probes={probes} " +
                      $"avgProbe={(probes > 0 ? _probeMsTotal / probes : 0):0.0} ms probeTimeouts={Interlocked.Read(ref _probeTimeouts)}");
        foreach (var s in _status)
        {
            var i = s.Info;
            sb.AppendLine($"#{s.Index} {(i.IsPrimary ? "primary  " : "secondary")} {i.MonitorName,-8} {i.Bounds} dpi={i.Dpi} ({i.ScalePercent}%) edge={i.Edge}");
            if (s.Probe is { } p)
                sb.AppendLine($"    probe: {p.Source} {p.Elapsed.TotalMilliseconds:0} ms, {p.Obstacles.Count} obstacles, main={p.MainCluster}{(p.Error is null ? "" : $" [{p.Error}]")}");
            if (s.Layout is { } l)
            {
                sb.AppendLine($"    zones: {string.Join("  ", l.Zones.Select(z => $"{z.Kind}[{z.Start}..{z.End}]={z.Length}px"))}");
                foreach (var pl in l.Placements)
                    sb.AppendLine($"    {pl.Id}: {pl.Zone} {pl.Level} {pl.Rect}");
            }
            if (s.HostBroken) sb.AppendLine("    HOST BROKEN (will be recreated)");
        }
        return sb.ToString();
    }

    private void WatchLoop()
    {
        Log.Info("Taskbar watcher started");
        while (!_stop)
        {
            bool signaled = _signal.WaitOne(_relaxed ? RelaxedTickInterval : TickInterval);
            if (_stop) break;
            if (signaled)
            {
                // Collapse bursts (display changes arrive in groups).
                while (!_stop && _signal.WaitOne(Debounce)) { }
            }

            try { Tick(); }
            catch (Exception ex) { Log.Error("Taskbar watcher tick failed", ex); }
        }
        Log.Info("Taskbar watcher stopped");
    }

    private void Tick()
    {
        var sw = Stopwatch.StartNew();
        var now = DateTime.UtcNow;
        foreach (var id in Health.TakeDueRestarts(now)) Log.Info($"Widget '{id}' comes back after its pause");
        bool reapply = Interlocked.Exchange(ref _reapplyRequested, 0) == 1;
        bool rebuild = Interlocked.Exchange(ref _rebuildRequested, 0) == 1;
        bool reprobeAll = Interlocked.Exchange(ref _reprobeRequested, 0) == 1 || rebuild;
        if (rebuild)
        {
            Log.Info($"Rebuild requested ({_reason})");
            foreach (var st in _states.Values) DisposeHost(st);
            _states.Clear();
        }
        else if (reprobeAll)
        {
            Log.Info($"Re-probe requested ({_reason})");
        }

        // 1) Discover taskbars.
        var found = TaskbarFinder.FindAll();
        var alive = found.Select(f => f.Hwnd).ToHashSet();
        foreach (var hwnd in _states.Keys.Where(h => !alive.Contains(h)).ToList())
        {
            Log.Info($"Taskbar 0x{hwnd:X} is gone");
            DisposeHost(_states[hwnd]);
            _states.Remove(hwnd);
        }

        var active = new List<State>(found.Count);
        for (int index = 0; index < found.Count; index++)
        {
            var info = found[index];
            bool forceProbe = reprobeAll;
            if (!_states.TryGetValue(info.Hwnd, out var st))
            {
                st = new State(info, NewHost(info, index), index);
                _states[info.Hwnd] = st;
                forceProbe = true;
                Log.Info($"Taskbar #{index} found: {(info.IsPrimary ? "primary" : "secondary")} {info.MonitorName} {info.Bounds} " +
                         $"dpi={info.Dpi} ({info.ScalePercent}%) edge={info.Edge} hwnd=0x{info.Hwnd:X}");
            }
            else if (st.Info != info || st.Index != index)
            {
                Log.Info($"Taskbar #{index} changed: {st.Info.Bounds}@{st.Info.Dpi} {st.Info.Edge} -> {info.Bounds}@{info.Dpi} {info.Edge}");
                st.Info = info;
                st.Index = index;
                st.NeedsApply = true;
                forceProbe = true;
            }

            if (st.Host.IsBroken)
            {
                Log.Warn($"Recreating widgets on taskbar #{index}");
                DisposeHost(st);
                st.Host = NewHost(info, index);
                st.NeedsApply = true;
                forceProbe = true;
            }

            if (reapply) st.NeedsApply = true;
            StartProbeIfDue(st, forceProbe);
            active.Add(st);
        }

        // 2) Wait (bounded) for probes; they run in parallel on the thread pool.
        var deadline = DateTime.UtcNow + ProbeBudget;
        foreach (var st in active) CollectProbe(st, deadline);

        // 3) Layout and hand off to the UI thread.
        var statuses = new List<TaskbarStatus>(active.Count);
        foreach (var st in active)
        {
            if (st.Probe is { HasData: true } probe)
            {
                var input = new TaskbarLayoutInput(st.Info.Bounds, st.Info.Scale, st.Info.Edge, probe.Obstacles, probe.MainCluster);
                // A widget paused after a fault leaves its space to the others until it comes back.
                var requests = st.Host.Requests.Where(r => Health.IsAvailable(r.Id, now)).ToList();
                var layout = LayoutEngine.Compute(input, requests, _layoutOptions, previous: st.Layout);
                var host = st.Host;
                if (st.NeedsApply || !layout.SameAs(st.Layout))
                {
                    st.Layout = layout;
                    st.NeedsApply = false;
                    double scale = st.Info.Scale;
                    var edge = st.Info.Edge;
                    Ui.Post(() => host.Apply(layout, scale, edge));
                    Log.Info($"Layout #{st.Index} ({probe.Source}, {probe.Elapsed.TotalMilliseconds:0} ms): " +
                             string.Join("; ", layout.Placements.Select(p => $"{p.Id} {p.Zone} {p.Level} {p.Rect}")));
                }
                else
                {
                    Ui.Post(() => host.EnsureOnTop(), DispatcherPriority.Background);
                }
            }
            statuses.Add(new TaskbarStatus(st.Index, st.Info, st.Probe, st.Layout, st.Host.IsBroken));
        }

        _status = statuses;
        _lastTickMs = sw.Elapsed.TotalMilliseconds;
        Interlocked.Increment(ref _ticks);
        StatusChanged?.Invoke(statuses);
    }

    private void StartProbeIfDue(State st, bool force)
    {
        if (st.Pending is not null) return; // still running from an earlier tick
        if (st.Host.Requests.Count == 0) return; // no widgets on this taskbar (turned off in the settings)
        if (!force && DateTime.UtcNow - st.LastProbeAt < (_relaxed ? RelaxedProbeInterval : ProbeInterval)) return;
        var info = st.Info;
        st.LastProbeAt = DateTime.UtcNow;
        st.Pending = Task.Run(() => TaskbarProbe.Probe(info));
    }

    private void CollectProbe(State st, DateTime deadline)
    {
        if (st.Pending is not { } pending) return;
        var remaining = deadline - DateTime.UtcNow;
        if (!pending.IsCompleted && (remaining <= TimeSpan.Zero || Task.WaitAny([pending], remaining) < 0))
        {
            if (!st.TimeoutLogged)
            {
                st.TimeoutLogged = true;
                Interlocked.Increment(ref _probeTimeouts);
                Log.Warn($"Probe of taskbar #{st.Index} still running after {ProbeBudget.TotalMilliseconds:0} ms; keeping last result");
            }
            return;
        }

        st.Pending = null;
        st.TimeoutLogged = false;
        if (pending.IsFaulted)
        {
            Log.Warn($"Probe of taskbar #{st.Index} failed: {pending.Exception?.GetBaseException().Message}");
            return;
        }

        var result = pending.Result;
        Interlocked.Increment(ref _probes);
        _probeMsTotal += result.Elapsed.TotalMilliseconds;

        // Right after Explorer (re)starts the XAML taskbar is not ready yet and the classic
        // child windows report bogus geometry (we saw the widget land on the tray for ~2 s).
        // Wait for UI Automation during a grace period instead of trusting the fallback.
        if (result.Source != "uia" && DateTime.UtcNow - st.DiscoveredAt < FallbackGrace)
        {
            if (!st.GraceLogged)
            {
                st.GraceLogged = true;
                Log.Info($"Taskbar #{st.Index}: XAML content not ready ({result.Error}); waiting up to {FallbackGrace.TotalSeconds:0} s before using the fallback");
            }
            return;
        }

        if (result.Error is not null && result.Error != st.Probe?.Error)
            Log.Warn($"Probe of taskbar #{st.Index} used {result.Source}: {result.Error}");
        if (!result.HasData && st.Probe?.HasData == true)
            Log.Warn($"Probe of taskbar #{st.Index} returned nothing; keeping last result");
        else
            st.Probe = result;
    }

    private TaskbarHost NewHost(TaskbarInfo info, int index)
    {
        IReadOnlyList<ModuleDefinition> modules;
        try { modules = _modulesFor(info); }
        catch (Exception ex)
        {
            Log.Error($"Could not decide the widgets of taskbar #{index}", ex);
            modules = [];
        }
        var host = new TaskbarHost(info.Hwnd, new WidgetContext(index, info.IsPrimary, info.MonitorName), modules,
                                   id => Health.IsAvailable(id, DateTime.UtcNow), OnWidgetFault, SeparatorColor);
        Ui.Post(() => _uiHosts.Add(host));
        return host;
    }

    private void DisposeHost(State st)
    {
        var host = st.Host;
        Ui.Post(() =>
        {
            _uiHosts.Remove(host);
            host.Dispose();
        });
    }

    /// <summary>Taskbar UI thread: an exception nothing caught. True when a widget was found at fault.</summary>
    private bool OnUiThreadFault(Exception exception)
    {
        var map = FaultAttribution.Map(_uiHosts.SelectMany(h => h.Views));
        if (FaultAttribution.Find(exception, map) is not { } id) return false;
        OnWidgetFault(id, exception);
        return true;
    }

    /// <summary>Taskbar UI thread: take the widget off every taskbar now, then let the next tick lay out the rest.</summary>
    private void OnWidgetFault(string id, Exception exception)
    {
        foreach (var host in _uiHosts) host.RemoveWidget(id);

        var decision = Health.RecordFault(id, DateTime.UtcNow);
        if (decision is null)
        {
            // The same failure again (queued updates of the removed widget, say): already handled.
            Log.Info($"Widget '{id}' failed again while off: {exception.GetType().Name}: {exception.Message}");
            return;
        }

        string what = decision.Disabled
            ? $"turned off after {decision.FaultCount} faults in {ModuleHealth.Window.TotalMinutes:0} min (until the settings change or Pulse restarts)"
            : $"restarting in {decision.RestartAfter!.Value.TotalSeconds:0} s (fault {decision.FaultCount} of {ModuleHealth.DisableAt} allowed in {ModuleHealth.Window.TotalMinutes:0} min)";
        Log.Error($"Widget '{id}' failed; the other widgets keep running. It is {what}", exception);
        try { ModuleFaulted?.Invoke(decision, exception); }
        catch (Exception ex) { Log.Error("ModuleFaulted handler failed", ex); }
        _signal.Set(); // lay out without it right away
    }

    public void Dispose()
    {
        _stop = true;
        _signal.Set();
        _watcher.Join(TimeSpan.FromSeconds(3));
        var hosts = _states.Values.Select(s => s.Host).ToList();
        _states.Clear();
        Ui.TryInvoke(() =>
        {
            hosts.ForEach(h => h.Dispose());
            _uiHosts.Clear();
        }, TimeSpan.FromSeconds(2));
        Ui.Dispose();
    }

    private sealed class State(TaskbarInfo info, TaskbarHost host, int index)
    {
        public TaskbarInfo Info { get; set; } = info;
        public TaskbarHost Host { get; set; } = host;
        public int Index { get; set; } = index;
        public DateTime DiscoveredAt { get; } = DateTime.UtcNow;
        public bool GraceLogged { get; set; }
        public ProbeResult? Probe { get; set; }
        public Task<ProbeResult>? Pending { get; set; }
        public DateTime LastProbeAt { get; set; }
        public bool TimeoutLogged { get; set; }
        public TaskbarLayoutResult? Layout { get; set; }
        public bool NeedsApply { get; set; } = true;
    }
}
