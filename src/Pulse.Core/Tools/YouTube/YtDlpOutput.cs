using System.Globalization;

namespace Pulse.Core.Tools.YouTube;

/// <summary>Which stream a progress line belongs to (a video is downloaded as separate video and audio streams).</summary>
public enum StreamPart { Unknown, Video, Audio }

public abstract record YtDlpEvent;
public sealed record TitleEvent(string Title) : YtDlpEvent;
public sealed record FileEvent(string Path) : YtDlpEvent;
public sealed record ProgressEvent(bool Finished, long Downloaded, long? Total, double? BytesPerSecond, int? EtaSeconds, StreamPart Part) : YtDlpEvent;
public sealed record PostProcessEvent(bool Finished, string Name) : YtDlpEvent;
public sealed record ErrorEvent(string Message) : YtDlpEvent;
public sealed record WarningEvent(string Message) : YtDlpEvent;

/// <summary>Reads one line of yt-dlp's output (stdout or stderr) as printed by <see cref="YtDlpCommand"/>.</summary>
public static class YtDlpOutput
{
    public static YtDlpEvent? Parse(string? line)
    {
        if (string.IsNullOrWhiteSpace(line)) return null;
        line = line.TrimEnd();
        if (line.StartsWith("ERROR:", StringComparison.Ordinal)) return new ErrorEvent(line[6..].Trim());
        if (line.StartsWith("WARNING:", StringComparison.Ordinal)) return new WarningEvent(line[8..].Trim());
        if (!line.StartsWith(YtDlpCommand.Marker, StringComparison.Ordinal)) return null;

        string rest = line[YtDlpCommand.Marker.Length..];
        int bar = rest.IndexOf('|');
        if (bar < 0) return null;
        string kind = rest[..bar], data = rest[(bar + 1)..];
        switch (kind)
        {
            case "title":
                return data.Length > 0 ? new TitleEvent(data) : null;
            case "file":
                return data.Length > 0 ? new FileEvent(data) : null;
            case "pp":
            {
                var f = data.Split('|');
                return f.Length >= 2 ? new PostProcessEvent(f[0] == "finished", f[1]) : null;
            }
            case "dl":
            {
                // status|downloaded|total|total estimate|speed|eta|vcodec
                var f = data.Split('|');
                if (f.Length < 7) return null;
                long downloaded = (long)(Number(f[1]) ?? 0);
                double? total = Number(f[2]) ?? Number(f[3]);
                var part = f[6] switch
                {
                    "none" => StreamPart.Audio,
                    "NA" or "" => StreamPart.Unknown,
                    _ => StreamPart.Video,
                };
                return new ProgressEvent(f[0] == "finished", downloaded, total is { } t ? (long)t : null, Number(f[4]),
                    Number(f[5]) is { } eta ? (int)Math.Round(eta) : null, part);
            }
            default:
                return null;
        }
    }

    /// <summary>yt-dlp writes "NA" for a value it does not know.</summary>
    private static double? Number(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) && double.IsFinite(v) && v >= 0 ? v : null;

    /// <summary>The Hungarian name of a post-processing step.</summary>
    public static string StepName(string postProcessor) => postProcessor switch
    {
        "Merger" => "Összefűzés",
        "ExtractAudio" => "MP3-ra alakítás",
        "Metadata" => "Adatok beírása",
        "EmbedThumbnail" => "Borítókép beágyazása",
        "MoveFiles" => "Áthelyezés",
        _ when postProcessor.StartsWith("Fixup", StringComparison.Ordinal) => "Javítás",
        _ => "Feldolgozás",
    };
}

public enum JobStatus { Queued, Starting, Downloading, Processing, Done, Failed, Canceled }

/// <summary>One download as the panel shows it. Immutable; the downloader replaces it on every change.</summary>
/// <param name="Progress">Overall, 0..1: the streams and the processing after them together.</param>
/// <param name="StagePercent">The current step's own percentage, when it has one.</param>
public sealed record DownloadJob(
    long Id,
    DownloadRequest Request,
    JobStatus Status,
    string? Title = null,
    string Stage = "Várakozik",
    double Progress = 0,
    double? StagePercent = null,
    double? BytesPerSecond = null,
    int? EtaSeconds = null,
    int StreamsDone = 0,
    StreamPart CurrentPart = StreamPart.Unknown,
    string? FilePath = null,
    long? FileBytes = null,
    string? Error = null)
{
    public bool IsActive => Status is JobStatus.Starting or JobStatus.Downloading or JobStatus.Processing;
    public bool IsFinished => Status is JobStatus.Done or JobStatus.Failed or JobStatus.Canceled;
    public string DisplayTitle => Title ?? Request.Url;
}

/// <summary>How the events of yt-dlp move a job forward (pure, so it can be tested line by line).</summary>
public static class JobProgress
{
    // Share of the whole for each stream: a video is two streams (video, then audio), then the merge.
    private static readonly (double From, double To)[] VideoStreams = [(0, 0.80), (0.80, 0.95)];
    private static readonly (double From, double To)[] AudioStreams = [(0, 0.85)];
    private const double ProcessingStart = 0.95, AudioProcessingStart = 0.85, ProcessingEnd = 0.99;

    public static DownloadJob Apply(DownloadJob job, YtDlpEvent e)
    {
        switch (e)
        {
            case TitleEvent t:
                return job with { Title = t.Title };
            case FileEvent f:
                return job with { FilePath = f.Path };
            case ProgressEvent p:
            {
                var ranges = job.Request.Kind == DownloadKind.Audio ? AudioStreams : VideoStreams;
                var (from, to) = ranges[Math.Min(job.StreamsDone, ranges.Length - 1)];
                double fraction = p.Finished ? 1 : p.Total is > 0 ? Math.Clamp((double)p.Downloaded / p.Total.Value, 0, 1) : 0;
                double overall = Math.Max(job.Progress, from + (to - from) * fraction);
                var part = p.Part != StreamPart.Unknown ? p.Part : job.CurrentPart;
                return job with
                {
                    Status = JobStatus.Downloading,
                    Stage = StageName(job.Request.Kind, part),
                    Progress = overall,
                    StagePercent = p.Total is > 0 || p.Finished ? fraction * 100 : null,
                    BytesPerSecond = p.Finished ? null : p.BytesPerSecond,
                    EtaSeconds = p.Finished ? null : p.EtaSeconds,
                    StreamsDone = p.Finished ? job.StreamsDone + 1 : job.StreamsDone,
                    CurrentPart = part,
                };
            }
            case PostProcessEvent pp:
            {
                double start = job.Request.Kind == DownloadKind.Audio ? AudioProcessingStart : ProcessingStart;
                return job with
                {
                    Status = JobStatus.Processing,
                    Stage = YtDlpOutput.StepName(pp.Name),
                    Progress = Math.Max(job.Progress, pp.Finished ? Math.Min(ProcessingEnd, job.Progress + 0.01) : start),
                    StagePercent = null,
                    BytesPerSecond = null,
                    EtaSeconds = null,
                };
            }
            case ErrorEvent err:
                return job with { Error = err.Message };
            default:
                return job;
        }
    }

    private static string StageName(DownloadKind kind, StreamPart part) =>
        kind == DownloadKind.Audio ? "Letöltés" : part switch
        {
            StreamPart.Audio => "Hang letöltése",
            StreamPart.Video => "Videó letöltése",
            _ => "Letöltés",
        };

    /// <summary>A Hungarian line for a failed download: the known cases in plain words, the rest as yt-dlp said it.</summary>
    public static string ExplainError(string? message)
    {
        if (string.IsNullOrWhiteSpace(message)) return "A yt-dlp hibával állt le.";
        string m = message;
        if (m.Contains("is not a valid URL", StringComparison.OrdinalIgnoreCase) || m.Contains("Unsupported URL", StringComparison.OrdinalIgnoreCase))
            return "Ez a link nem tölthető le (nem videó, vagy nem támogatott oldal).";
        if (m.Contains("Private video", StringComparison.OrdinalIgnoreCase)) return "Ez a videó privát.";
        if (m.Contains("confirm your age", StringComparison.OrdinalIgnoreCase)) return "Ez a videó korhatáros, bejelentkezés nélkül nem tölthető le.";
        if (m.Contains("members-only", StringComparison.OrdinalIgnoreCase) || m.Contains("Join this channel", StringComparison.OrdinalIgnoreCase))
            return "Ez a videó csak a csatorna tagjainak érhető el.";
        if (m.Contains("Video unavailable", StringComparison.OrdinalIgnoreCase) || m.Contains("This video is unavailable", StringComparison.OrdinalIgnoreCase))
            return "A videó nem érhető el (törölték, vagy nálunk nem nézhető).";
        if (m.Contains("Premieres in", StringComparison.OrdinalIgnoreCase) || m.Contains("live event will begin", StringComparison.OrdinalIgnoreCase))
            return "A videó még nem indult el.";
        if (m.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase) && m.Contains("not found", StringComparison.OrdinalIgnoreCase))
            return "Ehhez FFmpeg kell, de nem található.";
        // "[youtube] abc: Some message" -> "Some message"
        int colon = m.StartsWith('[') ? m.IndexOf(": ", StringComparison.Ordinal) : -1;
        return colon > 0 ? m[(colon + 2)..] : m;
    }
}
