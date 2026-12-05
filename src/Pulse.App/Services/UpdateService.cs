using Pulse.Core;
using Velopack;
using Velopack.Sources;

namespace Pulse.App.Services;

/// <summary>
/// Updates from the GitHub releases of the Pulse repository (Velopack). Only an installed copy
/// updates itself; a dev build reports that and does nothing. A new version is downloaded in the
/// background (a small delta when possible) and installed at the next start, or at once on
/// request. Thread-safe; events are raised on background threads.
/// </summary>
internal sealed class UpdateService : IDisposable
{
    public const string RepositoryUrl = "https://github.com/BLINT15/Pulse";
    private static readonly TimeSpan FirstCheck = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan Interval = TimeSpan.FromHours(6);

    private readonly UpdateManager? _manager;
    private readonly Timer _timer;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();
    private VelopackAsset? _ready;
    private string _status;
    private bool _busy;

    public UpdateService(bool automatic)
    {
        try
        {
            var manager = new UpdateManager(new GithubSource(RepositoryUrl, accessToken: null, prerelease: false));
            if (manager.IsInstalled) _manager = manager;
        }
        catch (Exception ex)
        {
            Log.Warn($"Updates: not available ({ex.Message})");
        }
        _ready = _manager?.UpdatePendingRestart;
        _status = _manager is null
            ? "Ez nem telepített példány (fejlesztői build), ezért nem frissül magától."
            : _ready is { } pending ? $"A {pending.Version} letöltve, a Pulse következő indításakor települ." : $"Pulse {CurrentVersion}";
        Log.Info(_manager is null ? "Updates: not an installed copy; off" : $"Updates: installed copy {CurrentVersion} ({_manager.AppId}), source {RepositoryUrl}");
        _timer = new Timer(_ => _ = CheckAsync(), null, Timeout.Infinite, Timeout.Infinite);
        Configure(automatic);
    }

    /// <summary>The status line or the ready update changed.</summary>
    public event Action? Changed;

    /// <summary>A new version was downloaded (its version); it installs at the next start.</summary>
    public event Action<string>? Downloaded;

    public bool IsInstalled => _manager is not null;

    /// <summary>The installed copy's package id (Velopack's AppId), or null for a dev build.</summary>
    public string? AppId => _manager?.AppId;

    public string CurrentVersion =>
        _manager?.CurrentVersion?.ToString() ?? typeof(UpdateService).Assembly.GetName().Version?.ToString(3) ?? "?";

    public string Status
    {
        get { lock (_lock) return _status; }
    }

    public bool Busy
    {
        get { lock (_lock) return _busy; }
    }

    /// <summary>The downloaded version waiting for a restart, or null.</summary>
    public string? ReadyVersion
    {
        get { lock (_lock) return _ready?.Version.ToString(); }
    }

    public DateTime? LastCheck { get; private set; }

    /// <summary>Automatic: a check 2 minutes after the start, then every 6 hours.</summary>
    public void Configure(bool automatic)
    {
        if (_manager is null) return;
        _timer.Change(automatic ? FirstCheck : Timeout.InfiniteTimeSpan, automatic ? Interval : Timeout.InfiniteTimeSpan);
    }

    /// <summary>Looks for a new version and downloads it. Never throws.</summary>
    public async Task CheckAsync()
    {
        if (_manager is null)
        {
            SetStatus(Status, busy: false);
            return;
        }
        if (!await _gate.WaitAsync(0).ConfigureAwait(false)) return; // a check is running
        try
        {
            if (ReadyVersion is { } waiting)
            {
                SetStatus($"A {waiting} letöltve, a Pulse következő indításakor települ.", busy: false);
                return;
            }
            SetStatus("Frissítés keresése…", busy: true);
            var info = await _manager.CheckForUpdatesAsync().ConfigureAwait(false);
            LastCheck = DateTime.Now;
            if (info is null)
            {
                Log.Info($"Updates: {CurrentVersion} is the latest");
                SetStatus($"Pulse {CurrentVersion}: ez a legfrissebb változat.", busy: false);
                return;
            }

            string version = info.TargetFullRelease.Version.ToString();
            Log.Info($"Updates: {version} available ({(info.DeltasToTarget.Length > 0 ? $"{info.DeltasToTarget.Length} delta" : "full")}), downloading");
            int shown = -1;
            await _manager.DownloadUpdatesAsync(info, percent =>
            {
                if (percent / 10 == shown) return;
                shown = percent / 10;
                SetStatus($"A {version} letöltése… {percent}%", busy: true);
            }).ConfigureAwait(false);
            lock (_lock) _ready = info.TargetFullRelease;
            Log.Info($"Updates: {version} downloaded; installs at the next start");
            SetStatus($"A {version} letöltve, a Pulse következő indításakor települ.", busy: false);
            Downloaded?.Invoke(version);
        }
        catch (Exception ex)
        {
            Log.Warn($"Updates: check failed: {ex.Message}");
            SetStatus($"Nem sikerült frissítést keresni ({ex.Message}). Később újra próbálom.", busy: false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Installs the downloaded update as soon as Pulse has exited, then starts it again. The caller
    /// then shuts Pulse down normally (tray icon, widgets). False if nothing is ready.
    /// </summary>
    public bool PrepareRestart()
    {
        VelopackAsset? ready;
        lock (_lock) ready = _ready;
        if (_manager is null || ready is null) return false;
        Log.Info($"Updates: restarting into {ready.Version}");
        _manager.WaitExitThenApplyUpdates(ready, silent: true, restart: true);
        return true;
    }

    public string Describe() =>
        $"updates: {(IsInstalled ? $"installed {CurrentVersion} ({_manager!.AppId})" : "not installed (dev build)")}, " +
        $"ready: {ReadyVersion ?? "none"}, last check: {LastCheck?.ToString("yyyy-MM-dd HH:mm") ?? "never"}; status: {Status}";

    private void SetStatus(string status, bool busy)
    {
        lock (_lock)
        {
            _status = status;
            _busy = busy;
        }
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Error("Updates: Changed subscriber failed", ex); }
    }

    public void Dispose() => _timer.Dispose();
}
