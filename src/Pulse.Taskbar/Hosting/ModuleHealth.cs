using System.Diagnostics;
using System.Text;

namespace Pulse.Taskbar.Hosting;

/// <summary>What happened to a module after a fault.</summary>
/// <param name="FaultCount">Faults within <see cref="ModuleHealth.Window"/>, this one included.</param>
/// <param name="RestartAfter">Pause before the module comes back; null when it stays off.</param>
public sealed record FaultDecision(string ModuleId, int FaultCount, TimeSpan? RestartAfter)
{
    public bool Disabled => RestartAfter is null;
}

/// <summary>
/// Fault bookkeeping per module (widget). A module that fails is taken off the taskbars and comes
/// back after a growing pause; one that keeps failing stays off until the settings change or the
/// app restarts. The other modules keep running throughout. Thread-safe.
/// </summary>
public sealed class ModuleHealth
{
    /// <summary>Pauses before the 1st, 2nd and 3rd restart.</summary>
    public static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(60)];

    /// <summary>Faults older than this are forgotten.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    /// <summary>The fault that turns a module off (one more than there are restarts).</summary>
    public static int DisableAt => Backoff.Length + 1;

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new();

    /// <summary>
    /// Counts a fault, unless the module is already off: a failure often repeats (every frame,
    /// every update) until the module is gone, and that is still one fault. Null when ignored.
    /// </summary>
    public FaultDecision? RecordFault(string id, DateTime now)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(id, out var entry)) _entries[id] = entry = new Entry();
            if (entry.Disabled || now < entry.ResumeAt) return null;

            entry.Faults.RemoveAll(t => now - t >= Window);
            entry.Faults.Add(now);
            entry.TotalFaults++;
            int count = entry.Faults.Count;
            if (count >= DisableAt)
            {
                entry.Disabled = true;
                entry.RestartPending = false;
                return new FaultDecision(id, count, null);
            }

            var pause = Backoff[count - 1];
            entry.ResumeAt = now + pause;
            entry.RestartPending = true;
            return new FaultDecision(id, count, pause);
        }
    }

    /// <summary>False while the module is paused after a fault or turned off.</summary>
    public bool IsAvailable(string id, DateTime now)
    {
        lock (_gate)
        {
            return !_entries.TryGetValue(id, out var entry) || (!entry.Disabled && now >= entry.ResumeAt);
        }
    }

    /// <summary>Modules whose pause has ended since the last call: rebuild so they come back.</summary>
    public IReadOnlyList<string> TakeDueRestarts(DateTime now)
    {
        lock (_gate)
        {
            List<string>? due = null;
            foreach (var (id, entry) in _entries)
            {
                if (!entry.RestartPending || now < entry.ResumeAt) continue;
                entry.RestartPending = false;
                (due ??= []).Add(id);
            }
            return due ?? (IReadOnlyList<string>)[];
        }
    }

    /// <summary>Forget every fault (the settings changed: the user may have fixed or retried something).</summary>
    public void Reset()
    {
        lock (_gate) _entries.Clear();
    }

    /// <summary>Modules turned off after repeated faults.</summary>
    public IReadOnlyList<string> DisabledModules()
    {
        lock (_gate) return _entries.Where(e => e.Value.Disabled).Select(e => e.Key).Order().ToList();
    }

    public string Describe(DateTime now)
    {
        lock (_gate)
        {
            if (_entries.Count == 0) return "no widget faults";
            var sb = new StringBuilder();
            foreach (var (id, e) in _entries.OrderBy(e => e.Key))
            {
                string state = e.Disabled ? "OFF until settings change/restart"
                    : now < e.ResumeAt ? $"paused, back in {(e.ResumeAt - now).TotalSeconds:0} s"
                    : "running";
                sb.AppendLine($"{id}: {state}; {e.Faults.Count(t => now - t < Window)} fault(s) in the last {Window.TotalMinutes:0} min, {e.TotalFaults} total");
            }
            return sb.ToString();
        }
    }

    private sealed class Entry
    {
        public List<DateTime> Faults { get; } = [];
        public int TotalFaults { get; set; }
        public DateTime ResumeAt { get; set; }
        public bool RestartPending { get; set; }
        public bool Disabled { get; set; }
    }
}

/// <summary>Thrown by the "fault" test command; names the module it pretends to come from.</summary>
public sealed class InjectedFaultException(string moduleId, string kind)
    : Exception($"Injected '{kind}' fault for widget '{moduleId}' (test)")
{
    public string ModuleId { get; } = moduleId;
}

/// <summary>
/// Finds which module an exception on the shared taskbar UI thread came from: by convention each
/// widget's code lives in its own namespace (Pulse.Widgets.Media, ...), so the first stack frame
/// in a widget namespace names it. Shared helper namespaces (controls, theme) are not widget
/// namespaces, so the search continues past them to the widget that called them.
/// </summary>
public static class FaultAttribution
{
    /// <param name="idByNamespace">Widget namespace → module id; sub-namespaces count too.</param>
    public static string? Find(Exception exception, IReadOnlyDictionary<string, string> idByNamespace)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e is InjectedFaultException injected) return injected.ModuleId;
        }
        if (idByNamespace.Count == 0) return null;

        for (var e = exception; e is not null; e = e.InnerException)
        {
            StackFrame[] frames;
            try { frames = new StackTrace(e, fNeedFileInfo: false).GetFrames(); }
            catch (Exception) { continue; }
            foreach (var frame in frames)
            {
                string? ns = frame.GetMethod()?.DeclaringType?.Namespace;
                if (ns is null) continue;
                if (idByNamespace.TryGetValue(ns, out var id)) return id;
                foreach (var (prefix, owner) in idByNamespace)
                {
                    if (ns.Length > prefix.Length && ns[prefix.Length] == '.' && ns.StartsWith(prefix, StringComparison.Ordinal))
                        return owner;
                }
            }
        }
        return null;
    }

    /// <summary>
    /// Namespace → module id for the given views; a namespace shared by two different modules is
    /// left out, since it cannot tell them apart.
    /// </summary>
    public static IReadOnlyDictionary<string, string> Map(IEnumerable<(string Id, Type ViewType)> views)
    {
        var map = new Dictionary<string, string>(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (id, type) in views)
        {
            if (type.Namespace is not { } ns) continue;
            if (map.TryGetValue(ns, out var existing) && existing != id) ambiguous.Add(ns);
            else map[ns] = id;
        }
        foreach (var ns in ambiguous) map.Remove(ns);
        return map;
    }
}
