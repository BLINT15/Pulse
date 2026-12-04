using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Win32;

namespace Pulse.Core.Tools.YouTube;

/// <summary>
/// Pulse's own copy of yt-dlp (the official yt-dlp.exe from GitHub) in %LOCALAPPDATA%\Pulse\tools.
/// YouTube changes often and old yt-dlp versions stop working, so the copy is kept current: at
/// most once a day, when the tool is used, Pulse asks GitHub for the latest release and replaces
/// the file. A download is used only if its SHA-256 matches the release's SHA2-256SUMS.
/// FFmpeg (merging, MP3) and a JavaScript runtime (YouTube's checks) are not installed here: the
/// ones already on the machine are found on the PATH.
/// </summary>
public sealed class YtDlpInstaller
{
    public const string Repository = "yt-dlp/yt-dlp";
    private const string AssetName = "yt-dlp.exe";
    private const string SumsName = "SHA2-256SUMS";
    public static readonly TimeSpan CheckInterval = TimeSpan.FromHours(24);

    private static readonly HttpClient Http = CreateClient();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _gate = new(1, 1);
    private ToolPaths? _paths;
    private string _status = "";
    private bool _busy;
    private int _discovering;

    public YtDlpInstaller(string? directory = null)
    {
        Directory = directory ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Pulse", "tools");
        LoadState();
        _status = Installed ? $"yt-dlp {InstalledVersion ?? "?"}" : "A yt-dlp még nincs letöltve.";
    }

    public string Directory { get; }
    public string ExePath => Path.Combine(Directory, AssetName);
    private string StatePath => Path.Combine(Directory, "yt-dlp.json");
    public bool Installed => File.Exists(ExePath);
    public string? InstalledVersion { get; private set; }
    public DateTime? LastCheckUtc { get; private set; }

    /// <summary>Raised (on any thread) when the status line or the tools change.</summary>
    public event Action? Changed;

    /// <summary>A Hungarian line for the panel: version, or what is happening now.</summary>
    public string Status
    {
        get { lock (_lock) return _status; }
    }

    public bool Busy
    {
        get { lock (_lock) return _busy; }
    }

    /// <summary>
    /// The helper programs, or null while yt-dlp is not installed. FFmpeg and the runtime are
    /// looked up once; the first call may take a moment (it runs "node --version"), so a UI
    /// thread uses <see cref="KnownPaths"/> and <see cref="DiscoverInBackground"/>.
    /// </summary>
    public ToolPaths? Paths
    {
        get
        {
            if (!Installed) return null;
            lock (_lock)
                if (_paths is not null) return _paths;
            var found = new ToolPaths(ExePath, FindFfmpeg(), FindJsRuntime());
            lock (_lock) return _paths ??= found;
        }
    }

    /// <summary>The helpers if they were looked up already; never blocks.</summary>
    public ToolPaths? KnownPaths
    {
        get
        {
            if (!Installed) return null;
            lock (_lock) return _paths;
        }
    }

    /// <summary>Looks the helpers up on the thread pool (if not yet), then raises <see cref="Changed"/>.</summary>
    public void DiscoverInBackground()
    {
        if (!Installed || KnownPaths is not null || Interlocked.Exchange(ref _discovering, 1) == 1) return;
        _ = Task.Run(() =>
        {
            try { _ = Paths; }
            finally { Interlocked.Exchange(ref _discovering, 0); }
            Changed?.Invoke();
        });
    }

    /// <summary>Look for FFmpeg and the runtime again (e.g. after the user installed one).</summary>
    public void Rediscover()
    {
        lock (_lock) _paths = null;
        Changed?.Invoke();
    }

    /// <summary>
    /// Installs yt-dlp if missing, and updates it if the last check was more than a day ago (or
    /// <paramref name="force"/>). <paramref name="mayReplace"/> says whether the file may be
    /// replaced now (not while a download is using it). Never throws; false if yt-dlp is unusable.
    /// </summary>
    public async Task<bool> EnsureCurrentAsync(bool force, Func<bool>? mayReplace = null, CancellationToken ct = default)
    {
        if (Installed && !force && LastCheckUtc is { } last && DateTime.UtcNow - last < CheckInterval) return true;
        if (!await _gate.WaitAsync(0, ct).ConfigureAwait(false))
        {
            // Another check is running: wait for it, then report what it left.
            await _gate.WaitAsync(ct).ConfigureAwait(false);
            _gate.Release();
            return Installed;
        }
        try
        {
            SetStatus(Installed ? "Frissítés keresése…" : "A yt-dlp letöltése…", busy: true);
            var release = await LatestReleaseAsync(ct).ConfigureAwait(false);
            LastCheckUtc = DateTime.UtcNow;
            if (Installed && release.Tag == InstalledVersion)
            {
                SaveState();
                SetStatus($"yt-dlp {InstalledVersion} (a legfrissebb)", busy: false);
                return true;
            }
            if (Installed && mayReplace is not null && !mayReplace())
            {
                // Try again next time; the old version keeps working until then.
                LastCheckUtc = null;
                SetStatus($"yt-dlp {InstalledVersion} (új verzió: {release.Tag}, a letöltés után frissül)", busy: false);
                return true;
            }

            await DownloadAsync(release, ct).ConfigureAwait(false);
            InstalledVersion = release.Tag;
            SaveState();
            Log.Info($"yt-dlp {release.Tag} installed to {ExePath}");
            SetStatus($"yt-dlp {release.Tag} (a legfrissebb)", busy: false);
            return true;
        }
        catch (OperationCanceledException)
        {
            SetStatus(Installed ? $"yt-dlp {InstalledVersion}" : "A yt-dlp letöltése megszakadt.", busy: false);
            return Installed;
        }
        catch (Exception ex)
        {
            Log.Warn($"yt-dlp update failed: {ex.GetType().Name}: {ex.Message}");
            LastCheckUtc = Installed ? DateTime.UtcNow - CheckInterval + TimeSpan.FromHours(1) : null; // retry in an hour
            SetStatus(Installed
                ? $"yt-dlp {InstalledVersion} (a frissítés nem sikerült: {ex.Message})"
                : $"A yt-dlp letöltése nem sikerült: {ex.Message}", busy: false);
            return Installed;
        }
        finally
        {
            _gate.Release();
        }
    }

    private sealed record Release(string Tag, string ExeUrl, string SumsUrl, long Size);

    private static async Task<Release> LatestReleaseAsync(CancellationToken ct)
    {
        using var response = await Http.GetAsync($"https://api.github.com/repos/{Repository}/releases/latest", ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        var root = doc.RootElement;
        string tag = root.GetProperty("tag_name").GetString() ?? throw new InvalidDataException("no tag");
        string? exe = null, sums = null;
        long size = 0;
        foreach (var asset in root.GetProperty("assets").EnumerateArray())
        {
            string? name = asset.GetProperty("name").GetString();
            string? url = asset.GetProperty("browser_download_url").GetString();
            if (name == AssetName)
            {
                exe = url;
                size = asset.GetProperty("size").GetInt64();
            }
            else if (name == SumsName) sums = url;
        }
        if (exe is null || sums is null) throw new InvalidDataException($"release {tag} has no {AssetName} or {SumsName}");
        return new Release(tag, exe, sums, size);
    }

    private async Task DownloadAsync(Release release, CancellationToken ct)
    {
        System.IO.Directory.CreateDirectory(Directory);
        string sums = await Http.GetStringAsync(release.SumsUrl, ct).ConfigureAwait(false);
        string expected = Sha256Sums.Find(sums, AssetName) ?? throw new InvalidDataException($"{SumsName} has no line for {AssetName}");

        string temp = ExePath + ".download";
        try
        {
            using (var response = await Http.GetAsync(release.ExeUrl, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false))
            {
                response.EnsureSuccessStatusCode();
                long total = response.Content.Headers.ContentLength ?? release.Size;
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var target = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
                var buffer = new byte[81920];
                long done = 0;
                int lastPercent = -1;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                    done += read;
                    int percent = total > 0 ? (int)(done * 100 / total) : 0;
                    if (percent != lastPercent)
                    {
                        lastPercent = percent;
                        SetStatus($"A yt-dlp {release.Tag} letöltése… {percent}%", busy: true);
                    }
                }
            }

            string actual;
            await using (var file = File.OpenRead(temp))
                actual = Convert.ToHexStringLower(await SHA256.HashDataAsync(file, ct).ConfigureAwait(false));
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("a letöltött fájl ellenőrzőösszege nem egyezik");

            File.Move(temp, ExePath, overwrite: true);
            lock (_lock) _paths = null;
        }
        finally
        {
            try { File.Delete(temp); } catch { /* already moved, or retried next time */ }
        }
    }

    private void SetStatus(string status, bool busy)
    {
        lock (_lock)
        {
            _status = status;
            _busy = busy;
        }
        try { Changed?.Invoke(); }
        catch (Exception ex) { Log.Error("yt-dlp status subscriber failed", ex); }
    }

    private void LoadState()
    {
        try
        {
            if (!File.Exists(StatePath)) return;
            using var doc = JsonDocument.Parse(File.ReadAllText(StatePath));
            if (doc.RootElement.TryGetProperty("version", out var v)) InstalledVersion = v.GetString();
            if (doc.RootElement.TryGetProperty("checkedUtc", out var c) && c.TryGetDateTime(out var at)) LastCheckUtc = at.ToUniversalTime();
        }
        catch (Exception ex)
        {
            Log.Warn($"yt-dlp state unreadable: {ex.Message}");
        }
    }

    private void SaveState()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["version"] = InstalledVersion,
                ["checkedUtc"] = LastCheckUtc,
            }));
        }
        catch (Exception ex)
        {
            Log.Warn($"yt-dlp state not saved: {ex.Message}");
        }
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        // GitHub wants a User-Agent; a generic one, nothing about the user.
        client.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("Pulse-taskbar-app", "1.0"));
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return client;
    }

    // ---- the programs already on the machine ------------------------------------------------

    /// <summary>
    /// The PATH folders: this process's, and the current ones from the registry (a tool installed
    /// after Pulse started is on the registry PATH but not yet on the inherited one).
    /// </summary>
    private static IEnumerable<string> PathFolders()
    {
        var parts = new List<string?> { Environment.GetEnvironmentVariable("PATH") };
        try
        {
            parts.Add(Registry.CurrentUser.OpenSubKey("Environment")?.GetValue("Path") as string);
            parts.Add(Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment")?.GetValue("Path") as string);
        }
        catch
        {
            // The process PATH alone is fine.
        }
        return parts.Where(p => p is not null)
            .SelectMany(p => p!.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(Environment.ExpandEnvironmentVariables)
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static string? FindOnPath(string exe) =>
        PathFolders().Select(dir => Path.Combine(dir, exe)).FirstOrDefault(File.Exists);

    private static string? FindFfmpeg()
    {
        var ffmpeg = FindOnPath("ffmpeg.exe");
        if (ffmpeg is not null && File.Exists(Path.Combine(Path.GetDirectoryName(ffmpeg)!, "ffprobe.exe"))) return Path.GetDirectoryName(ffmpeg);
        return ffmpeg is null ? null : Path.GetDirectoryName(ffmpeg);
    }

    /// <summary>Deno (yt-dlp's default), else Node.js 22 or newer (the oldest the solver supports).</summary>
    private static string? FindJsRuntime()
    {
        if (FindOnPath("deno.exe") is { } deno) return "deno:" + deno;
        if (FindOnPath("node.exe") is { } node && NodeMajorVersion(node) >= 22) return "node:" + node;
        return null;
    }

    private static int NodeMajorVersion(string node)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(node, "--version")
            {
                CreateNoWindow = true,
                UseShellExecute = false,
                RedirectStandardOutput = true,
            });
            if (p is null) return 0;
            string v = p.StandardOutput.ReadToEnd().Trim().TrimStart('v');
            p.WaitForExit(5000);
            return int.TryParse(v.Split('.')[0], out int major) ? major : 0;
        }
        catch
        {
            return 0;
        }
    }

    public string Describe()
    {
        var paths = Paths;
        return $"yt-dlp: {(Installed ? InstalledVersion ?? "?" : "not installed")} at {ExePath}; last check {LastCheckUtc?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "never"}; " +
               $"ffmpeg {paths?.FfmpegDirectory ?? "not found"}; js runtime {paths?.JsRuntime ?? "not found"}; status: {Status}";
    }
}

/// <summary>Reads a "SHA2-256SUMS" file: "&lt;hash&gt;  &lt;name&gt;" (or "&lt;hash&gt; *&lt;name&gt;") per line.</summary>
public static class Sha256Sums
{
    public static string? Find(string sums, string fileName)
    {
        foreach (var raw in sums.Split('\n'))
        {
            var line = raw.Trim();
            int space = line.IndexOf(' ');
            if (space != 64) continue;
            string name = line[space..].Trim().TrimStart('*');
            if (name == fileName && line[..64].All(Uri.IsHexDigit)) return line[..64].ToLowerInvariant();
        }
        return null;
    }
}
