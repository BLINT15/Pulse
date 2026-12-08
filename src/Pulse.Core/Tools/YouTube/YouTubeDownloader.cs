using System.Diagnostics;
using System.Text;

namespace Pulse.Core.Tools.YouTube;

/// <summary>
/// Downloads with yt-dlp, one at a time, in the order they were asked for. Each download works
/// in its own temporary folder (parts, separate streams), so a cancelled or failed download
/// leaves nothing behind in the target folder. The list lives in memory only.
/// Thread-safe; events are raised on background threads.
/// </summary>
public sealed class YouTubeDownloader : IToolProgress, IDisposable
{
    private readonly YtDlpInstaller _installer;
    private readonly object _lock = new();
    private readonly List<DownloadJob> _jobs = []; // oldest first
    private readonly SemaphoreSlim _work = new(0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Task _worker;
    private long _nextId;
    private Process? _process;
    private long _runningId;
    private bool _cancelRequested;

    public YouTubeDownloader(YtDlpInstaller installer)
    {
        _installer = installer;
        _worker = Task.Run(WorkAsync);
    }

    public YtDlpInstaller Installer => _installer;

    /// <summary>
    /// The login cookies (cookies.txt text) for a site, or null; asked at the start of each
    /// download. Only Instagram has one today. The text goes into the job's temporary folder for
    /// yt-dlp and is deleted with it.
    /// </summary>
    public Func<VideoSite, string?>? CookiesFor { get; set; }

    /// <summary>The list changed (a job was added, moved on, or removed).</summary>
    public event Action? Changed;

    /// <summary>A job finished: done, failed or cancelled.</summary>
    public event Action<DownloadJob>? Finished;

    public event Action? ProgressChanged;

    /// <summary>Newest first.</summary>
    public IReadOnlyList<DownloadJob> Jobs
    {
        get { lock (_lock) return _jobs.AsEnumerable().Reverse().ToList(); }
    }

    public bool IsRunning
    {
        get { lock (_lock) return _jobs.Any(j => j.IsActive); }
    }

    public double? OverallProgress
    {
        get
        {
            lock (_lock)
            {
                var pending = _jobs.Where(j => !j.IsFinished).ToList();
                if (pending.Count == 0) return null;
                // The running one counts as its progress, the waiting ones as 0.
                return pending.Sum(j => j.Progress) / pending.Count;
            }
        }
    }

    public long Enqueue(DownloadRequest request)
    {
        long id = Interlocked.Increment(ref _nextId);
        lock (_lock) _jobs.Add(new DownloadJob(id, request, JobStatus.Queued));
        Log.Info($"YouTube: queued #{id} ({request.Kind}, {request.Quality}) {request.Url}");
        RaiseChanged();
        _work.Release();
        return id;
    }

    public void Cancel(long id)
    {
        Process? process = null;
        lock (_lock)
        {
            int i = _jobs.FindIndex(j => j.Id == id);
            if (i < 0) return;
            if (_jobs[i].Status == JobStatus.Queued)
            {
                _jobs[i] = _jobs[i] with { Status = JobStatus.Canceled, Stage = "Megszakítva" };
            }
            else if (_jobs[i].IsActive && _runningId == id)
            {
                _cancelRequested = true;
                process = _process;
            }
        }
        if (process is not null)
        {
            try { process.Kill(entireProcessTree: true); } // yt-dlp may be running FFmpeg
            catch (Exception ex) { Log.Warn($"YouTube: could not stop #{id}: {ex.Message}"); }
        }
        RaiseChanged();
    }

    /// <summary>A failed or cancelled job again, as a new job with the same request.</summary>
    public long? Retry(long id)
    {
        DownloadRequest? request;
        lock (_lock) request = _jobs.FirstOrDefault(j => j.Id == id && j.Status is JobStatus.Failed or JobStatus.Canceled)?.Request;
        if (request is null) return null;
        Remove(id);
        return Enqueue(request);
    }

    public void Remove(long id)
    {
        lock (_lock)
        {
            int i = _jobs.FindIndex(j => j.Id == id && j.IsFinished);
            if (i < 0) return;
            _jobs.RemoveAt(i);
        }
        RaiseChanged();
    }

    public void ClearFinished()
    {
        lock (_lock) _jobs.RemoveAll(j => j.IsFinished);
        RaiseChanged();
    }

    private async Task WorkAsync()
    {
        while (!_stop.IsCancellationRequested)
        {
            try { await _work.WaitAsync(_stop.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { return; }

            DownloadJob? job;
            lock (_lock)
            {
                job = _jobs.FirstOrDefault(j => j.Status == JobStatus.Queued);
                if (job is null) continue;
                job = job with { Status = JobStatus.Starting, Stage = "Indul…" };
                Replace(job);
                _runningId = job.Id;
                _cancelRequested = false;
            }
            RaiseChanged();

            try
            {
                job = await RunAsync(job).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                Log.Error($"YouTube: #{job.Id} failed unexpectedly", ex);
                job = job with { Status = JobStatus.Failed, Stage = "Hiba", Error = ex.Message };
            }

            lock (_lock)
            {
                Replace(job);
                _runningId = 0;
                _process = null;
            }
            RaiseChanged();
            try { Finished?.Invoke(job); }
            catch (Exception ex) { Log.Error("YouTube: Finished subscriber failed", ex); }
        }
    }

    private async Task<DownloadJob> RunAsync(DownloadJob job)
    {
        // Install or update yt-dlp first (at most once a day); nothing runs yet, so it may be replaced.
        if (!await _installer.EnsureCurrentAsync(force: false, mayReplace: () => true, _stop.Token).ConfigureAwait(false) || _installer.Paths is not { } tools)
            return job with { Status = JobStatus.Failed, Stage = "Hiba", Error = _installer.Status };
        lock (_lock)
            if (_cancelRequested) return job with { Status = JobStatus.Canceled, Stage = "Megszakítva" };

        string temp = Path.Combine(_installer.Directory, "work", job.Id.ToString(System.Globalization.CultureInfo.InvariantCulture) + "-" + Environment.ProcessId);
        Directory.CreateDirectory(temp);
        Directory.CreateDirectory(job.Request.Folder);
        var site = VideoLinks.SiteOf(job.Request.Url);
        string? cookiesFile = null;
        string? cookies = null;
        try { cookies = CookiesFor?.Invoke(site); }
        catch (Exception ex) { Log.Warn($"YouTube: #{job.Id} login cookies unreadable: {ex.Message}"); }
        if (!string.IsNullOrEmpty(cookies))
        {
            cookiesFile = Path.Combine(temp, "cookies.txt");
            File.WriteAllText(cookiesFile, cookies);
            Log.Info($"YouTube: #{job.Id} uses the {site} login");
        }
        var args = YtDlpCommand.Build(job.Request, temp, tools, cookiesFile);

        var psi = new ProcessStartInfo(tools.YtDlp)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = temp,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // yt-dlp is Python: without these it writes titles in the console code page and loses characters.
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        psi.Environment["PYTHONUTF8"] = "1";

        var sw = Stopwatch.StartNew();
        string? lastError = null;
        bool loginRejected = false;
        var current = job with { Status = JobStatus.Downloading, Stage = "Indul…" };
        lock (_lock) Replace(current);
        RaiseChanged();

        void OnLine(string? line)
        {
            var e = YtDlpOutput.Parse(line);
            if (e is null) return;
            if (e is WarningEvent w)
            {
                if (w.Message.Contains("cookies are no longer valid", StringComparison.OrdinalIgnoreCase)) loginRejected = true;
                if (!w.Message.StartsWith("Unknown codec", StringComparison.Ordinal)) Log.Info($"YouTube: #{job.Id} warning: {w.Message}");
                return;
            }
            if (e is ErrorEvent err) lastError = err.Message;
            lock (_lock)
            {
                current = JobProgress.Apply(current, e);
                Replace(current);
            }
            RaiseChanged();
        }

        using var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => OnLine(e.Data);
        process.ErrorDataReceived += (_, e) => OnLine(e.Data);
        try
        {
            process.Start();
        }
        catch (Exception ex)
        {
            TryDelete(temp);
            return job with { Status = JobStatus.Failed, Stage = "Hiba", Error = $"A yt-dlp nem indult el: {ex.Message}" };
        }
        try { process.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { /* exited already */ }
        lock (_lock) _process = process;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync().ConfigureAwait(false);
        process.WaitForExit(); // flushes the remaining output events

        bool canceled;
        lock (_lock) canceled = _cancelRequested;
        int code = process.ExitCode;
        TryDelete(temp);

        lock (_lock) job = current;
        if (canceled)
        {
            Log.Info($"YouTube: #{job.Id} cancelled after {sw.Elapsed.TotalSeconds:0} s");
            return job with { Status = JobStatus.Canceled, Stage = "Megszakítva", BytesPerSecond = null, EtaSeconds = null };
        }
        if (code != 0)
        {
            Log.Warn($"YouTube: #{job.Id} failed ({code}) after {sw.Elapsed.TotalSeconds:0} s: {lastError}");
            string error = JobProgress.ExplainFailure(lastError, usedLogin: cookiesFile is not null, loginRejected);
            return job with { Status = JobStatus.Failed, Stage = "Hiba", Error = error, BytesPerSecond = null, EtaSeconds = null };
        }

        long? bytes = job.FilePath is { } f && File.Exists(f) ? new FileInfo(f).Length : null;
        Log.Info($"YouTube: #{job.Id} done in {sw.Elapsed.TotalSeconds:0} s, {bytes ?? 0} bytes: {job.FilePath}");
        return job with
        {
            Status = JobStatus.Done, Stage = "Kész", Progress = 1, StagePercent = null, BytesPerSecond = null, EtaSeconds = null,
            FileBytes = bytes, Error = null,
        };
    }

    private void Replace(DownloadJob job)
    {
        int i = _jobs.FindIndex(j => j.Id == job.Id);
        if (i >= 0) _jobs[i] = job;
    }

    private void RaiseChanged()
    {
        try
        {
            Changed?.Invoke();
            ProgressChanged?.Invoke();
        }
        catch (Exception ex)
        {
            Log.Error("YouTube: Changed subscriber failed", ex);
        }
    }

    /// <summary>The temporary folder; the files in it may be locked for a moment after the process ends.</summary>
    private static void TryDelete(string directory)
    {
        for (int attempt = 0; attempt < 5; attempt++)
        {
            try
            {
                if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
                return;
            }
            catch (IOException) { Thread.Sleep(200); }
            catch (UnauthorizedAccessException) { Thread.Sleep(200); }
        }
        Log.Warn($"YouTube: could not delete {directory}");
    }

    /// <summary>Removes temporary folders left by an earlier Pulse (e.g. one that was closed mid-download).</summary>
    public void CleanUpOldWork()
    {
        string work = Path.Combine(_installer.Directory, "work");
        if (!Directory.Exists(work)) return;
        string mine = "-" + Environment.ProcessId;
        foreach (var dir in Directory.EnumerateDirectories(work))
            if (!dir.EndsWith(mine, StringComparison.Ordinal)) TryDelete(dir);
    }

    public string Describe()
    {
        var jobs = Jobs;
        var sb = new StringBuilder($"youtube: {jobs.Count} jobs, {(IsRunning ? "running" : "idle")}; {_installer.Describe()}");
        foreach (var j in jobs)
            sb.Append($"\n  #{j.Id} {j.Status} {j.Request.Kind}/{j.Request.Quality} {j.Progress:P0} [{j.Stage}] {j.DisplayTitle}" +
                      (j.FilePath is { } f ? $" -> {f} ({j.FileBytes ?? 0} bytes)" : "") + (j.Error is { } e ? $" error: {e}" : ""));
        return sb.ToString();
    }

    /// <summary>Stops a running download (Pulse is closing) and the worker.</summary>
    public void Dispose()
    {
        _stop.Cancel();
        Process? process;
        lock (_lock)
        {
            _cancelRequested = true;
            process = _process;
        }
        try { process?.Kill(entireProcessTree: true); } catch { /* gone */ }
    }
}
