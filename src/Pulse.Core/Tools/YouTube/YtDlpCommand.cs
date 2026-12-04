namespace Pulse.Core.Tools.YouTube;

public enum DownloadKind { Video, Audio }

/// <summary>
/// Video choices. The MP4 ones prefer H.264 + AAC (plays everywhere; YouTube offers H.264 up to
/// 1080p), <see cref="Original"/> takes the best streams as they are (VP9/AV1 up to 4K) in MKV.
/// </summary>
public enum VideoQuality { Mp4Best, Mp4720, Mp4480, Original }

public sealed record DownloadRequest(string Url, DownloadKind Kind, VideoQuality Quality, string Folder);

/// <summary>The helper programs: yt-dlp itself, FFmpeg's folder (merging, MP3) and a JavaScript runtime for YouTube.</summary>
/// <param name="JsRuntime">yt-dlp's --js-runtimes value ("node:C:\...\node.exe"); null: none found.</param>
public sealed record ToolPaths(string YtDlp, string? FfmpegDirectory, string? JsRuntime);

/// <summary>
/// The yt-dlp command line for one download. Pulse reads yt-dlp's output through its own
/// marked lines (title, progress, post-processing, final file), so the rest of the output can
/// change between yt-dlp versions without breaking anything.
/// </summary>
public static class YtDlpCommand
{
    public const string Marker = "PULSE|";

    public static int HeightOf(VideoQuality quality) => quality switch
    {
        VideoQuality.Mp4720 => 720,
        VideoQuality.Mp4480 => 480,
        _ => 1080,
    };

    /// <param name="tempDirectory">Intermediate files (parts, separate video and audio) go here; only the result reaches the target folder.</param>
    public static IReadOnlyList<string> Build(DownloadRequest request, string tempDirectory, ToolPaths tools)
    {
        var a = new List<string>
        {
            "--ignore-config",   // a yt-dlp config of the user's own must not change what Pulse gets
            "--no-playlist",     // a link from a playlist: just that video
            "--newline", "--progress", "--no-colors",
            "--no-mtime",        // the file gets today's date, so it is on top in Downloads
            "--trim-filenames", "180",
            "-P", "home:" + request.Folder,
            "-P", "temp:" + tempDirectory,
            "-o", "%(title)s.%(ext)s",
            "--no-simulate",
            "--print", "video:" + Marker + "title|%(title)s",
            "--print", "after_move:" + Marker + "file|%(filepath)s",
            "--progress-template", "download:" + Marker + "dl|%(progress.status)s|%(progress.downloaded_bytes)s|%(progress.total_bytes)s|" +
                                   "%(progress.total_bytes_estimate)s|%(progress.speed)s|%(progress.eta)s|%(info.vcodec)s",
            "--progress-template", "postprocess:" + Marker + "pp|%(progress.status)s|%(progress.postprocessor)s",
        };
        if (tools.FfmpegDirectory is { } ffmpeg)
        {
            a.Add("--ffmpeg-location");
            a.Add(ffmpeg);
        }
        if (tools.JsRuntime is { } js)
        {
            a.Add("--js-runtimes");
            a.Add(js);
        }

        if (request.Kind == DownloadKind.Audio)
        {
            a.AddRange(["-f", "ba/b", "-x", "--audio-format", "mp3", "--audio-quality", "0", "--embed-metadata"]);
            if (tools.FfmpegDirectory is not null) a.Add("--embed-thumbnail");
        }
        else if (tools.FfmpegDirectory is null)
        {
            // Without FFmpeg nothing can be merged: only the ready-made files (usually 360p).
            a.AddRange(["-f", "b[ext=mp4]/b"]);
        }
        else if (request.Quality == VideoQuality.Original)
        {
            a.AddRange(["-f", "bv*+ba/b", "--merge-output-format", "mkv"]);
        }
        else
        {
            a.AddRange(["-f", "bv*+ba/b", "-S", $"res:{HeightOf(request.Quality)},vcodec:h264,acodec:aac", "--merge-output-format", "mp4"]);
        }

        a.Add("--"); // whatever the link looks like, it is never read as an option
        a.Add(request.Url);
        return a;
    }
}
