using Pulse.Core.Settings;

namespace Pulse.Core.Home;

/// <summary>One entity of the panel with its state (null: Home Assistant does not know it, or no connection yet).</summary>
public sealed record HomeTileState(HomeTile Tile, HaState? State)
{
    public string EntityId => Tile.EntityId;
    public string Domain => HaState.DomainOf(Tile.EntityId);
    public string Name => Tile.Name.Length > 0 ? Tile.Name : State?.Name ?? Tile.EntityId;
}

/// <summary>What the home widget and its panel show.</summary>
public sealed record HomeSnapshot(HomeConnectionState Connection, string? Problem, IReadOnlyList<HomeTileState> Tiles)
{
    public static HomeSnapshot Empty { get; } = new(HomeConnectionState.Off, null, []);

    public bool Connected => Connection == HomeConnectionState.Connected;

    /// <summary>Switched-on lights, switches, TVs… among the tiles.</summary>
    public int OnCount => Tiles.Count(t => HomeText.IsOn(t.State));

    /// <summary>Tiles Home Assistant knows that can be switched at all (the count's "of").</summary>
    public int SwitchableCount => Tiles.Count(t => t.State is not null && HomeActions.IsSwitchable(t.Domain));
}

/// <summary>
/// The home widget's data: the panel's entities from the settings, their live states from
/// <see cref="HomeConnection"/>, and the actions on them. Thread-safe; <see cref="Changed"/> comes
/// on any thread.
/// </summary>
public sealed class HomeService : IAsyncDisposable
{
    private readonly HomeConnection _connection;
    private HomeSettings _settings = new();
    private HomeSnapshot _snapshot = HomeSnapshot.Empty;

    public HomeService(HomeConnection? connection = null)
    {
        _connection = connection ?? new HomeConnection();
        _connection.Changed += Rebuild;
    }

    public event Action<HomeSnapshot>? Changed;

    public HomeSnapshot Snapshot => Volatile.Read(ref _snapshot);

    public HomeConnection Connection => _connection;

    /// <summary>
    /// The panel and hotkeys (<paramref name="home"/>) and where Home Assistant is: its address and
    /// token. Without either, or with nothing to follow, there is no connection.
    /// </summary>
    public void Configure(HomeSettings home, string url, string? token)
    {
        Volatile.Write(ref _settings, home);
        HomeConnectionOptions? options = null;
        if (url.Length > 0 && token is { Length: > 0 })
        {
            try { options = new HomeConnectionOptions(HaApiClient.WebSocketUri(url), token); }
            catch (Exception ex) when (ex is UriFormatException or ArgumentException) { Log.Warn($"Home: '{url}' is not an address ({ex.Message})"); }
        }
        _connection.Configure(options, home.Watched());
        Rebuild();
    }

    /// <summary>The state of any watched entity (a hotkey's, for its note).</summary>
    public HaState? StateOf(string entityId) => _connection.States.GetValueOrDefault(entityId);

    /// <summary>Does <paramref name="action"/> to the entity; null when it worked, otherwise why not.</summary>
    public Task<string?> RunAsync(string entityId, HomeAction action) =>
        HomeActions.Call(entityId, action) is { } call ? _connection.CallAsync(call) : Task.FromResult<string?>("ez a művelet ennél az eszköznél nem érhető el");

    public Task<string?> CallAsync(HomeCall call) => _connection.CallAsync(call);

    public Task<IReadOnlyList<HaEntityInfo>> ListEntitiesAsync(CancellationToken ct = default) => _connection.ListEntitiesAsync(ct);

    public void Retry() => _connection.Retry();

    public string Describe()
    {
        var s = Snapshot;
        string state = s.Connection switch
        {
            HomeConnectionState.Connected => $"connected (Home Assistant {_connection.HaVersion}) since {_connection.ConnectedSince:HH:mm:ss}",
            HomeConnectionState.Off => "off (no address, token or entity)",
            _ => $"{s.Connection.ToString().ToLowerInvariant()}{(s.Problem is { } p ? $" ({p})" : "")}",
        };
        var settings = Volatile.Read(ref _settings);
        var lines = new List<string> { $"home: {state}; {s.Tiles.Count} tiles ({s.OnCount} on), {settings.Hotkeys.Length} hotkeys" };
        foreach (var t in s.Tiles) lines.Add($"  {t.EntityId}: {(t.State is { } st ? st.State : "-")} | {HomeText.State(t.State)}");
        return string.Join("\n", lines);
    }

    public async ValueTask DisposeAsync()
    {
        _connection.Changed -= Rebuild;
        await _connection.DisposeAsync().ConfigureAwait(false);
    }

    private void Rebuild()
    {
        var settings = Volatile.Read(ref _settings);
        var states = _connection.States;
        var tiles = settings.Tiles.Select(t => new HomeTileState(t, states.GetValueOrDefault(t.EntityId))).ToList();
        var snapshot = new HomeSnapshot(_connection.State, _connection.Problem, tiles);
        Volatile.Write(ref _snapshot, snapshot);
        try { Changed?.Invoke(snapshot); }
        catch (Exception ex) { Log.Error("Home: a change handler failed", ex); }
    }
}
