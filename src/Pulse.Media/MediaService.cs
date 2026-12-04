using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Pulse.Core;
using Windows.Foundation;
using Windows.Media.Control;
using GsmtcSession = Windows.Media.Control.GlobalSystemMediaTransportControlsSession;
using GsmtcStatus = Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus;

namespace Pulse.Media;

/// <summary>
/// Follows the system's current media session (Spotify, browsers, ...) through
/// GlobalSystemMediaTransportControls and publishes immutable <see cref="MediaSnapshot"/>s.
/// WinRT events arrive on thread-pool threads; refreshes are coalesced and serialized, and
/// every WinRT call is guarded, because apps can vanish at any moment.
/// </summary>
public sealed class MediaService : IDisposable
{
    private const int CoverPixels = 160;
    private static readonly TimeSpan CoalesceDelay = TimeSpan.FromMilliseconds(120);
    private static readonly TimeSpan CoverTimeout = TimeSpan.FromSeconds(3);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly CancellationTokenSource _cts = new();
    private readonly Dictionary<string, string> _appNames = new(StringComparer.OrdinalIgnoreCase);
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private GsmtcSession? _session;
    private readonly TypedEventHandler<GsmtcSession, MediaPropertiesChangedEventArgs> _onProperties;
    private readonly TypedEventHandler<GsmtcSession, PlaybackInfoChangedEventArgs> _onPlayback;
    private readonly TypedEventHandler<GsmtcSession, TimelinePropertiesChangedEventArgs> _onTimeline;
    private int _refreshQueued;
    private string? _coverKey;
    private int _coverAttempts;
    private BitmapSource? _cover;
    private Color? _accent;
    private volatile MediaSnapshot? _current;
    private long _refreshes;
    private string? _lastLogged;

    public MediaService()
    {
        // Kept as fields: WinRT event removal needs the very same delegate instances.
        _onProperties = (_, _) => QueueRefresh();
        _onPlayback = (_, _) => QueueRefresh();
        _onTimeline = (_, _) => QueueRefresh();
    }

    /// <summary>The latest state, or null when no app reports media.</summary>
    public MediaSnapshot? Current => _current;

    /// <summary>Raised on a thread-pool thread whenever <see cref="Current"/> changes.</summary>
    public event Action<MediaSnapshot?>? Changed;

    public async Task StartAsync()
    {
        try
        {
            _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            _manager.CurrentSessionChanged += (_, _) => QueueRefresh();
            _manager.SessionsChanged += (_, _) => QueueRefresh();
            Log.Info("Media: system media session manager ready");
            QueueRefresh();
        }
        catch (Exception ex)
        {
            Log.Error("Media: could not open the system media session manager", ex);
        }
    }

    // ---- commands (fire-and-forget from any thread; never block a UI thread) ----------------

    public void TogglePlayPause() => Run("play/pause", s => s.TryTogglePlayPauseAsync().AsTask());

    public void Next() => Run("next", s => s.TrySkipNextAsync().AsTask());

    public void Previous() => Run("previous", s => s.TrySkipPreviousAsync().AsTask());

    public void Seek(TimeSpan position) =>
        Run($"seek {MediaSnapshot.Format(position)}", s => s.TryChangePlaybackPositionAsync(position.Ticks).AsTask());

    private void Run(string what, Func<GsmtcSession, Task<bool>> command)
    {
        var session = _session;
        if (session is null) return;
        _ = Task.Run(async () =>
        {
            try
            {
                bool ok = await command(session).WaitAsync(TimeSpan.FromSeconds(3));
                Log.Info($"Media: {what} -> {(ok ? "ok" : "refused by the app")}");
            }
            catch (Exception ex)
            {
                Log.Warn($"Media: {what} failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            }
        });
    }

    public string Describe()
    {
        var sessions = "";
        try
        {
            sessions = string.Join(", ", _manager?.GetSessions().Select(s => AppName(s.SourceAppUserModelId)) ?? []);
        }
        catch (Exception ex)
        {
            sessions = $"? ({ex.Message})";
        }
        return $"media: {(_current?.Describe() ?? "nothing playing")}\n" +
               $"sessions: [{sessions}] refreshes={Interlocked.Read(ref _refreshes)}";
    }

    // ---- refresh ------------------------------------------------------------------------

    private void QueueRefresh()
    {
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(CoalesceDelay, _cts.Token);
                Interlocked.Exchange(ref _refreshQueued, 0);
                await _gate.WaitAsync(_cts.Token);
                try { await RefreshAsync(); }
                finally { _gate.Release(); }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Log.Warn($"Media: refresh failed: {ex.GetType().Name} 0x{ex.HResult:X8} {ex.Message}");
            }
        });
    }

    private async Task RefreshAsync()
    {
        Interlocked.Increment(ref _refreshes);
        var session = PickSession();
        if (!ReferenceEquals(session, _session)) Attach(session);

        if (session is null)
        {
            Publish(null);
            return;
        }

        GlobalSystemMediaTransportControlsSessionMediaProperties? props = null;
        try
        {
            props = await session.TryGetMediaPropertiesAsync().AsTask().WaitAsync(CoverTimeout, _cts.Token);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug($"Media: properties unavailable: {ex.Message}");
        }

        var info = session.GetPlaybackInfo();
        var timeline = session.GetTimelineProperties();
        string title = props?.Title ?? "";
        string artist = props?.Artist is { Length: > 0 } a ? a : props?.AlbumArtist ?? "";
        string album = props?.AlbumTitle ?? "";

        // The cover only changes with the track; apps often send the new title first and the
        // picture a moment later, so we retry while it is missing.
        string key = $"{session.SourceAppUserModelId}|{title}|{artist}|{album}";
        if (key != _coverKey)
        {
            _coverKey = key;
            _coverAttempts = 0;
            _cover = null;
            _accent = null;
        }
        if (_cover is null && _coverAttempts < 4 && props?.Thumbnail is { } thumb)
        {
            _coverAttempts++;
            if (await LoadCoverAsync(thumb) is { } cover)
            {
                _cover = cover;
                _accent = PickAccent(cover);
            }
            else if (_coverAttempts < 4)
            {
                QueueRefresh(); // try again shortly
            }
        }

        var controls = info.Controls;
        Publish(new MediaSnapshot(
            SourceAppId: session.SourceAppUserModelId,
            AppName: AppName(session.SourceAppUserModelId),
            Title: title,
            Artist: artist,
            Album: album,
            Cover: _cover,
            Accent: _accent,
            State: info.PlaybackStatus switch
            {
                GsmtcStatus.Playing => PlaybackState.Playing,
                GsmtcStatus.Paused => PlaybackState.Paused,
                GsmtcStatus.Changing => PlaybackState.Changing,
                _ => PlaybackState.Stopped,
            },
            CanPlayPause: controls.IsPlayPauseToggleEnabled || controls.IsPlayEnabled || controls.IsPauseEnabled,
            CanNext: controls.IsNextEnabled,
            CanPrevious: controls.IsPreviousEnabled,
            CanSeek: controls.IsPlaybackPositionEnabled,
            Position: timeline.Position - timeline.StartTime,
            Duration: timeline.EndTime - timeline.StartTime,
            PositionUpdatedAt: timeline.LastUpdatedTime,
            PlaybackRate: info.PlaybackRate is { } rate and > 0 ? rate : 1.0));
    }

    /// <summary>The system's current session; if it has none, a playing one, else any.</summary>
    private GsmtcSession? PickSession()
    {
        if (_manager is null) return null;
        try
        {
            if (_manager.GetCurrentSession() is { } current) return current;
            var sessions = _manager.GetSessions();
            return sessions.FirstOrDefault(s => s.GetPlaybackInfo().PlaybackStatus == GsmtcStatus.Playing)
                   ?? sessions.FirstOrDefault();
        }
        catch (Exception ex)
        {
            Log.Debug($"Media: listing sessions failed: {ex.Message}");
            return null;
        }
    }

    private void Attach(GsmtcSession? session)
    {
        if (_session is { } old)
        {
            try
            {
                old.MediaPropertiesChanged -= _onProperties;
                old.PlaybackInfoChanged -= _onPlayback;
                old.TimelinePropertiesChanged -= _onTimeline;
            }
            catch { /* the app is gone */ }
        }
        _session = session;
        _coverKey = null;
        if (session is null)
        {
            Log.Info("Media: no media session");
            return;
        }
        session.MediaPropertiesChanged += _onProperties;
        session.PlaybackInfoChanged += _onPlayback;
        session.TimelinePropertiesChanged += _onTimeline;
        Log.Info($"Media: following {AppName(session.SourceAppUserModelId)} ({session.SourceAppUserModelId})");
    }

    private void Publish(MediaSnapshot? snapshot)
    {
        var previous = _current;
        if (previous == snapshot) return;
        _current = snapshot;

        // Log track and state changes, not position updates.
        string summary = snapshot is null ? "none" : $"{snapshot.State} '{snapshot.Title}' / '{snapshot.Artist}' [{snapshot.AppName}]";
        if (summary != _lastLogged)
        {
            _lastLogged = summary;
            Log.Info($"Media: {summary}");
        }

        foreach (var handler in Changed?.GetInvocationList() ?? [])
        {
            try { ((Action<MediaSnapshot?>)handler)(snapshot); }
            catch (Exception ex) { Log.Error("Media: Changed handler failed", ex); }
        }
    }

    // ---- album art ----------------------------------------------------------------------

    private async Task<BitmapSource?> LoadCoverAsync(Windows.Storage.Streams.IRandomAccessStreamReference reference)
    {
        try
        {
            using var stream = await reference.OpenReadAsync().AsTask().WaitAsync(CoverTimeout, _cts.Token);
            using var input = stream.AsStreamForRead();
            var bytes = new MemoryStream();
            await input.CopyToAsync(bytes, _cts.Token);
            if (bytes.Length == 0) return null;
            bytes.Position = 0;
            return DecodeCover(bytes);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Log.Debug($"Media: cover unavailable: {ex.GetType().Name} {ex.Message}");
            return null;
        }
    }

    internal static BitmapSource DecodeCover(Stream data)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
        image.DecodePixelWidth = CoverPixels;
        image.StreamSource = data;
        image.EndInit();

        // Spotify (and others) send a 300x300 picture with black bars on the sides for some
        // tracks; crop to the centered square so the cover fills its rounded box.
        BitmapSource result = image;
        if (image.PixelWidth > image.PixelHeight * 1.1 || image.PixelHeight > image.PixelWidth * 1.1)
        {
            int side = Math.Min(image.PixelWidth, image.PixelHeight);
            result = new CroppedBitmap(image, new System.Windows.Int32Rect(
                (image.PixelWidth - side) / 2, (image.PixelHeight - side) / 2, side, side));
        }
        result.Freeze();
        return result;
    }

    private static Color? PickAccent(BitmapSource cover)
    {
        try
        {
            // 24x24 is plenty for a dominant color and keeps this well under a millisecond.
            var small = new TransformedBitmap(cover, new ScaleTransform(24.0 / cover.PixelWidth, 24.0 / cover.PixelHeight));
            var bgra = new FormatConvertedBitmap(small, PixelFormats.Bgra32, null, 0);
            int stride = bgra.PixelWidth * 4;
            var pixels = new byte[stride * bgra.PixelHeight];
            bgra.CopyPixels(pixels, stride, 0);
            return Accent.Pick(pixels);
        }
        catch (Exception ex)
        {
            Log.Debug($"Media: accent color failed: {ex.Message}");
            return null;
        }
    }

    // ---- app names ----------------------------------------------------------------------

    private string AppName(string appId)
    {
        lock (_appNames)
        {
            if (_appNames.TryGetValue(appId, out var cached)) return cached;
            string name = ResolveAppName(appId);
            _appNames[appId] = name;
            return name;
        }
    }

    private static string ResolveAppName(string appId)
    {
        try
        {
            if (Windows.ApplicationModel.AppInfo.GetFromAppUserModelId(appId)?.DisplayInfo?.DisplayName is { Length: > 0 } display)
                return display;
        }
        catch
        {
            // Plain Win32 apps ("Spotify.exe") have no package info.
        }
        return FallbackAppName(appId);
    }

    /// <summary>"Spotify.exe" → "Spotify", "Microsoft.ZuneMusic_8wekyb3d8bbwe!App" → "ZuneMusic".</summary>
    internal static string FallbackAppName(string appId)
    {
        string name = appId;
        int bang = name.IndexOf('!');
        if (bang > 0) name = name[..bang];
        int underscore = name.IndexOf('_');
        if (underscore > 0) name = name[..underscore];
        if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) name = name[..^4];
        int slash = name.LastIndexOfAny(['\\', '/']);
        if (slash >= 0) name = name[(slash + 1)..];
        int dot = name.LastIndexOf('.');
        if (dot > 0 && dot < name.Length - 1) name = name[(dot + 1)..];
        return name.Length > 0 ? char.ToUpperInvariant(name[0]) + name[1..] : appId;
    }

    public void Dispose()
    {
        _cts.Cancel();
        Attach(null);
    }
}
