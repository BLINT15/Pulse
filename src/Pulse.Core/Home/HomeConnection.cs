using System.Collections.Immutable;
using System.Text.Json;

namespace Pulse.Core.Home;

public enum HomeConnectionState { Off, Connecting, Connected, Retrying, AuthFailed }

/// <summary>Where Home Assistant's API is and the token for it.</summary>
public sealed record HomeConnectionOptions(Uri Uri, string Token);

/// <summary>
/// Keeps a connection to Home Assistant's WebSocket API while there is something to follow: the
/// states of the watched entities stay current (subscribe_entities), and service calls go out on
/// it. Reconnects after 2/5/10/30/60 s; a refused token waits 5 minutes (or a new token).
/// </summary>
public sealed class HomeConnection : IAsyncDisposable
{
    private static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];
    private static readonly TimeSpan AuthPause = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(10);

    private readonly Func<Uri, string, CancellationToken, Task<HaApiClient>> _connect;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _gate = new();
    private readonly Dictionary<string, HaState> _states = new(StringComparer.Ordinal);
    private TaskCompletionSource _wake = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private HomeConnectionOptions? _options;
    private ImmutableSortedSet<string> _watched = [];
    private ImmutableDictionary<string, HaState> _snapshot = ImmutableDictionary<string, HaState>.Empty;
    private HomeConnectionState _state;
    private string? _problem;
    private HaApiClient? _client;
    private Task? _loop;

    /// <param name="connect">How to connect (the tests give their own); default: <see cref="HaApiClient.ConnectAsync"/>.</param>
    public HomeConnection(Func<Uri, string, CancellationToken, Task<HaApiClient>>? connect = null) =>
        _connect = connect ?? ((uri, token, ct) => HaApiClient.ConnectAsync(uri, token, ConnectTimeout, ct));

    /// <summary>The state changed, or a watched entity's state did (any thread).</summary>
    public event Action? Changed;

    public HomeConnectionState State { get { lock (_gate) return _state; } }

    /// <summary>Why the last attempt failed (Hungarian-free: for the log and the status line).</summary>
    public string? Problem { get { lock (_gate) return _problem; } }

    public DateTime? ConnectedSince { get; private set; }

    /// <summary>Home Assistant's version on the current connection.</summary>
    public string? HaVersion => _client?.HaVersion;

    /// <summary>The watched entities' states (those Home Assistant knows).</summary>
    public IReadOnlyDictionary<string, HaState> States => Volatile.Read(ref _snapshot);

    /// <summary>
    /// Where to connect (null: nowhere) and which entities to follow. With nothing to follow the
    /// connection stays closed. Cheap when nothing changed.
    /// </summary>
    public void Configure(HomeConnectionOptions? options, IReadOnlyCollection<string> watched)
    {
        var set = watched.ToImmutableSortedSet(StringComparer.Ordinal);
        lock (_gate)
        {
            if (options == _options && set.SetEquals(_watched)) return;
            _options = options;
            _watched = set;
        }
        _loop ??= Task.Run(LoopAsync);
        Wake();
    }

    /// <summary>Try again now instead of after the pause.</summary>
    public void Retry() => Wake();

    /// <summary>Calls a service; null when it worked, otherwise why not (for the log and a note).</summary>
    public async Task<string?> CallAsync(HomeCall call, CancellationToken ct = default)
    {
        var client = _client;
        if (client is null || !client.IsConnected) return "nincs kapcsolat a Home Assistanttel";
        try
        {
            await client.CommandAsync("call_service", w =>
            {
                w.WriteString("domain", call.Domain);
                w.WriteString("service", call.Service);
                w.WriteStartObject("target");
                w.WriteString("entity_id", call.EntityId);
                w.WriteEndObject();
                if (call.Temperature is { } t)
                {
                    w.WriteStartObject("service_data");
                    w.WriteNumber("temperature", t);
                    w.WriteEndObject();
                }
            }, ct).ConfigureAwait(false);
            Log.Info($"Home: {call}");
            return null;
        }
        catch (Exception ex) when (ex is HaApiException or IOException or TimeoutException)
        {
            Log.Warn($"Home: {call} failed ({ex.Message})");
            return ex.Message;
        }
    }

    /// <summary>
    /// Every entity Home Assistant has, with its name and area (for the picker). Uses the open
    /// connection, or opens one just for this.
    /// </summary>
    public async Task<IReadOnlyList<HaEntityInfo>> ListEntitiesAsync(CancellationToken ct = default)
    {
        var client = _client;
        if (client is not null && client.IsConnected) return await HaRegistry.ListAsync(client, ct).ConfigureAwait(false);
        HomeConnectionOptions? options;
        lock (_gate) options = _options;
        if (options is null) throw new InvalidOperationException("Home Assistant's address or token is missing");
        await using var once = await _connect(options.Uri, options.Token, ct).ConfigureAwait(false);
        return await HaRegistry.ListAsync(once, ct).ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        _stop.Cancel();
        Wake();
        if (_loop is { } loop)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
            catch (Exception) { /* stopping anyway */ }
        }
    }

    // ---- the loop -----------------------------------------------------------------------------

    private void Wake() => Interlocked.Exchange(ref _wake, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

    private async Task LoopAsync()
    {
        int failures = 0;
        while (!_stop.IsCancellationRequested)
        {
            var woken = Volatile.Read(ref _wake).Task; // before reading the settings: a change after this wakes us
            HomeConnectionOptions? options;
            ImmutableSortedSet<string> watched;
            lock (_gate)
            {
                options = _options;
                watched = _watched;
            }
            if (options is null || watched.Count == 0)
            {
                SetState(HomeConnectionState.Off, null);
                await WaitAsync(woken, Timeout.InfiniteTimeSpan).ConfigureAwait(false);
                continue;
            }

            SetState(HomeConnectionState.Connecting, null);
            HaApiClient client;
            try
            {
                client = await _connect(options.Uri, options.Token, _stop.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (_stop.IsCancellationRequested) { break; }
            catch (HaApiException ex) when (ex.AuthFailed)
            {
                Log.Warn($"Home: Home Assistant refused the token ({ex.Message}); next try in 5 minutes");
                SetState(HomeConnectionState.AuthFailed, ex.Message);
                await WaitAsync(woken, AuthPause).ConfigureAwait(false);
                continue;
            }
            catch (Exception ex)
            {
                var pause = Pauses[Math.Min(failures++, Pauses.Length - 1)];
                Log.Warn($"Home: could not connect to {options.Uri} ({ex.Message}); next try in {pause.TotalSeconds:0} s");
                SetState(HomeConnectionState.Retrying, ex.Message);
                await WaitAsync(woken, pause).ConfigureAwait(false);
                continue;
            }

            failures = 0;
            string reason = await RunAsync(client, options).ConfigureAwait(false);
            if (_stop.IsCancellationRequested) break;
            if (reason.Length > 0)
            {
                Log.Warn($"Home: the connection to Home Assistant closed ({reason}); reconnecting");
                SetState(HomeConnectionState.Retrying, reason);
                await WaitAsync(Volatile.Read(ref _wake).Task, Pauses[0]).ConfigureAwait(false);
            }
        }
        SetState(HomeConnectionState.Off, null);
    }

    /// <summary>One connection: follows the watched entities until it closes ("" when it closed for a new address or token).</summary>
    private async Task<string> RunAsync(HaApiClient client, HomeConnectionOptions options)
    {
        _client = client;
        ConnectedSince = DateTime.Now;
        Log.Info($"Home: connected to Home Assistant {client.HaVersion} at {options.Uri}");
        SetState(HomeConnectionState.Connected, null);
        ImmutableSortedSet<string>? followed = null;
        int? subscription = null;
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var woken = Volatile.Read(ref _wake).Task;
                ImmutableSortedSet<string> watched;
                lock (_gate)
                {
                    if (!Equals(_options, options) || _options is null) return "";
                    watched = _watched;
                }
                if (watched.Count == 0) return "";
                if (followed is null || !followed.SetEquals(watched))
                {
                    if (subscription is { } old)
                    {
                        try { await client.UnsubscribeAsync(old, _stop.Token).ConfigureAwait(false); }
                        catch (HaApiException) { /* already gone */ }
                    }
                    lock (_gate)
                    {
                        foreach (var id in _states.Keys.Where(k => !watched.Contains(k)).ToList()) _states.Remove(id);
                        Publish();
                    }
                    subscription = await client.SubscribeAsync("subscribe_entities",
                        w =>
                        {
                            w.WriteStartArray("entity_ids");
                            foreach (var id in watched) w.WriteStringValue(id);
                            w.WriteEndArray();
                        },
                        OnEntities, _stop.Token).ConfigureAwait(false);
                    followed = watched;
                    Log.Info($"Home: following {watched.Count} entities");
                }
                var closed = client.Completion;
                await Task.WhenAny(woken, closed).ConfigureAwait(false);
                if (closed.IsCompleted) return closed.Result;
            }
            return "";
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested) { return ""; }
        catch (Exception ex) { return ex.Message; }
        finally
        {
            _client = null;
            ConnectedSince = null;
            await client.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void OnEntities(JsonElement ev)
    {
        bool changed;
        lock (_gate)
        {
            changed = HaCompressedStates.Apply(_states, ev);
            if (changed) Publish();
        }
        if (changed) Raise();
    }

    /// <summary>Under the lock: the readers' copy of the states.</summary>
    private void Publish() => Volatile.Write(ref _snapshot, _states.ToImmutableDictionary(StringComparer.Ordinal));

    private void SetState(HomeConnectionState state, string? problem)
    {
        lock (_gate)
        {
            if (_state == state && _problem == problem) return;
            _state = state;
            _problem = problem;
            if (state != HomeConnectionState.Connected)
            {
                _states.Clear();
                Publish();
            }
        }
        Raise();
    }

    private void Raise()
    {
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Error("Home: a change handler failed", ex); }
    }

    private async Task WaitAsync(Task woken, TimeSpan pause)
    {
        try { await woken.WaitAsync(pause, _stop.Token).ConfigureAwait(false); }
        catch (TimeoutException) { /* the pause is over */ }
        catch (OperationCanceledException) { /* stopping */ }
    }
}
