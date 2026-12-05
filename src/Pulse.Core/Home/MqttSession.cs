using System.Net.Sockets;

namespace Pulse.Core.Home;

public enum MqttSessionState
{
    /// <summary>Not started, or stopped.</summary>
    Stopped,

    /// <summary>Not set up, or something says not now (see <see cref="MqttSession.Problem"/>); checked again every few seconds.</summary>
    Waiting,

    Connecting,
    Connected,

    /// <summary>The last attempt failed or the connection was lost; the next one comes after a pause.</summary>
    Retrying,
}

/// <summary>
/// An MQTT connection that keeps coming back: connects, lets the owner subscribe and publish
/// (<c>onConnected</c>), and after a lost connection or a failed attempt tries again after 2, 5,
/// 10, 30, then every 60 seconds (a wrong password: every 5 minutes). Thread-safe; events come on
/// the session's background task.
/// </summary>
public sealed class MqttSession : IAsyncDisposable
{
    private static readonly TimeSpan[] Pauses = [TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromSeconds(60)];
    private static readonly TimeSpan BadCredentialsPause = TimeSpan.FromMinutes(5);

    private readonly Func<MqttOptions?> _options;
    private readonly Func<MqttClient, CancellationToken, Task> _onConnected;
    private readonly Func<string?>? _blocker;
    private readonly object _gate = new();
    private CancellationTokenSource? _stop;
    private CancellationTokenSource _wake = new();
    private Task? _loop;
    private MqttClient? _client;
    private MqttSessionState _state;
    private string? _problem;
    private volatile bool _stopping;

    /// <param name="options">The connection to make; null: not set up (the session waits).</param>
    /// <param name="onConnected">Subscribe and publish what a new connection needs; an exception drops the connection.</param>
    /// <param name="blocker">A reason not to connect right now, or null.</param>
    public MqttSession(Func<MqttOptions?> options, Func<MqttClient, CancellationToken, Task> onConnected, Func<string?>? blocker = null)
    {
        _options = options;
        _onConnected = onConnected;
        _blocker = blocker;
    }

    /// <summary>How long a blocked or unconfigured session waits before looking again.</summary>
    public TimeSpan WaitingPoll { get; init; } = TimeSpan.FromSeconds(10);

    public MqttSessionState State { get { lock (_gate) return _state; } }

    /// <summary>Why it is not connected: the last error, or what it waits for. Null when connected.</summary>
    public string? Problem { get { lock (_gate) return _problem; } }

    /// <summary>The broker rejected the user name or password at the last attempt.</summary>
    public bool BadCredentials { get; private set; }

    public DateTime? ConnectedSince { get; private set; }

    /// <summary>Any thread: <see cref="State"/> or <see cref="Problem"/> changed.</summary>
    public event Action? StateChanged;

    /// <summary>Messages of the subscriptions, on the connection's reader task.</summary>
    public event Action<MqttMessage>? MessageReceived;

    public void Start()
    {
        lock (_gate)
        {
            if (_loop is not null) return;
            _stopping = false;
            _stop = new CancellationTokenSource();
            var stop = _stop.Token;
            _loop = Task.Run(() => RunAsync(stop));
        }
    }

    /// <summary>
    /// Publishes <paramref name="farewell"/> (e.g. "offline") if connected, disconnects and stops
    /// trying. <see cref="Start"/> starts it again.
    /// </summary>
    public async Task StopAsync(MqttMessage? farewell = null)
    {
        // Goodbye first, then stop the loop: cancelling first would let the loop close the
        // connection before the farewell is out.
        _stopping = true;
        MqttClient? client;
        lock (_gate) client = _client;
        if (client is { IsConnected: true })
        {
            if (farewell is not null)
            {
                try
                {
                    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                    await client.PublishAsync(farewell, timeout.Token).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException) { /* going anyway */ }
            }
            await client.DisconnectAsync().ConfigureAwait(false);
        }
        Task? loop;
        lock (_gate)
        {
            loop = _loop;
            _stop?.Cancel();
            _loop = null;
        }
        if (loop is not null)
        {
            try { await loop.WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); }
            catch (TimeoutException) { Log.Warn("MQTT: the session did not stop in 5 s"); }
        }
        SetState(MqttSessionState.Stopped, null);
    }

    /// <summary>Cuts a pause short: the next attempt starts now (after a resume, a settings change).</summary>
    public void Retry()
    {
        CancellationTokenSource old;
        lock (_gate)
        {
            old = _wake;
            _wake = new CancellationTokenSource();
        }
        old.Cancel(); // not disposed: a pause may be linking to it right now; it holds no timer
    }

    /// <summary>Publishes on the current connection; false when there is none or it broke.</summary>
    public async Task<bool> PublishAsync(MqttMessage message)
    {
        var client = _client;
        if (client is not { IsConnected: true }) return false;
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await client.PublishAsync(message, timeout.Token).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException)
        {
            return false;
        }
    }

    public async ValueTask DisposeAsync() => await StopAsync().ConfigureAwait(false);

    private async Task RunAsync(CancellationToken stop)
    {
        int failures = 0;
        while (!stop.IsCancellationRequested)
        {
            var options = _options();
            string? blocked = options is null ? "not set up" : _blocker?.Invoke();
            if (blocked is not null)
            {
                SetState(MqttSessionState.Waiting, blocked);
                await PauseAsync(WaitingPoll, stop).ConfigureAwait(false);
                continue;
            }

            SetState(MqttSessionState.Connecting, null);
            MqttClient? client = null;
            string problem;
            try
            {
                client = await MqttClient.ConnectAsync(options!, stop).ConfigureAwait(false);
                client.MessageReceived += Forward;
                lock (_gate) _client = client;
                await _onConnected(client, stop).ConfigureAwait(false);
                failures = 0;
                BadCredentials = false;
                ConnectedSince = DateTime.Now;
                SetState(MqttSessionState.Connected, null);
                Log.Info($"MQTT: connected to {options!.Host}:{options.Port} as {options.ClientId}");
                problem = await client.Completion.WaitAsync(stop).ConfigureAwait(false);
                if (!_stopping) Log.Info($"MQTT: connection ended: {problem}");
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                break;
            }
            catch (MqttException ex)
            {
                problem = ex.Message;
                BadCredentials = ex.BadCredentials;
            }
            catch (Exception ex) when (ex is SocketException or IOException or TimeoutException or OperationCanceledException)
            {
                problem = ex is SocketException s ? $"{options!.Host}:{options.Port} is not reachable ({s.SocketErrorCode})" : ex.Message;
            }
            finally
            {
                lock (_gate) _client = null;
                ConnectedSince = null;
                if (client is not null)
                {
                    client.MessageReceived -= Forward;
                    await client.DisposeAsync().ConfigureAwait(false);
                }
            }
            if (stop.IsCancellationRequested || _stopping) break;

            var pause = BadCredentials ? BadCredentialsPause : Pauses[Math.Min(failures, Pauses.Length - 1)];
            failures++;
            SetState(MqttSessionState.Retrying, problem);
            Log.Info($"MQTT: {problem}; trying again in {pause.TotalSeconds:0} s");
            await PauseAsync(pause, stop).ConfigureAwait(false);
        }
    }

    private void Forward(MqttMessage message) => MessageReceived?.Invoke(message);

    private async Task PauseAsync(TimeSpan pause, CancellationToken stop)
    {
        CancellationToken wake;
        lock (_gate) wake = _wake.Token;
        using var either = CancellationTokenSource.CreateLinkedTokenSource(stop, wake);
        try { await Task.Delay(pause, either.Token).ConfigureAwait(false); }
        catch (OperationCanceledException) { /* woken or stopped */ }
    }

    private void SetState(MqttSessionState state, string? problem)
    {
        lock (_gate)
        {
            if (_state == state && _problem == problem) return;
            _state = state;
            _problem = problem;
        }
        try { StateChanged?.Invoke(); }
        catch (Exception ex) { Log.Error("MQTT: state change handler failed", ex); }
    }
}
