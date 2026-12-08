using Pulse.Core.Settings;
using Pulse.Core.Tools.YouTube;

namespace Pulse.Core.Tests;

public sealed class YouTubeTests
{
    private const string Url = "https://www.youtube.com/watch?v=aqz-KE-bpKQ";
    private static readonly ToolPaths AllTools = new(@"C:\tools\yt-dlp.exe", @"C:\ffmpeg\bin", @"node:C:\node\node.exe");
    private static readonly ToolPaths NoTools = new(@"C:\tools\yt-dlp.exe", null, null);

    private static DownloadRequest Request(DownloadKind kind, VideoQuality quality = VideoQuality.Mp4Best) =>
        new(Url, kind, quality, @"C:\Users\me\Downloads");

    // ---- the command line ----

    [Fact]
    public void Command_ends_with_the_link_after_a_separator()
    {
        var args = YtDlpCommand.Build(Request(DownloadKind.Video) with { Url = "--exec=calc" }, @"C:\temp\1", AllTools);

        Assert.Equal("--", args[^2]);
        Assert.Equal("--exec=calc", args[^1]);
        Assert.Single(args, a => a == "--exec=calc");
    }

    [Fact]
    public void Command_ignores_user_config_and_keeps_temporary_files_apart()
    {
        var args = YtDlpCommand.Build(Request(DownloadKind.Video), @"C:\temp\1", AllTools);

        Assert.Contains("--ignore-config", args);
        Assert.Contains("--no-playlist", args);
        Assert.Equal(@"home:C:\Users\me\Downloads", After(args, "-P", 0));
        Assert.Equal(@"temp:C:\temp\1", After(args, "-P", 1));
        Assert.Equal(@"C:\ffmpeg\bin", After(args, "--ffmpeg-location"));
        Assert.Equal(@"node:C:\node\node.exe", After(args, "--js-runtimes"));
        Assert.Contains("--no-simulate", args); // --print alone would only simulate
    }

    [Theory]
    [InlineData(VideoQuality.Mp4Best, "res:1080,vcodec:h264,acodec:aac")]
    [InlineData(VideoQuality.Mp4720, "res:720,vcodec:h264,acodec:aac")]
    [InlineData(VideoQuality.Mp4480, "res:480,vcodec:h264,acodec:aac")]
    public void Mp4_video_prefers_h264_up_to_the_chosen_height(VideoQuality quality, string sort)
    {
        var args = YtDlpCommand.Build(Request(DownloadKind.Video, quality), @"C:\temp\1", AllTools);

        Assert.Equal("bv*+ba/b", After(args, "-f"));
        Assert.Equal(sort, After(args, "-S"));
        Assert.Equal("mp4", After(args, "--merge-output-format"));
    }

    [Fact]
    public void Original_quality_merges_into_mkv_without_sorting()
    {
        var args = YtDlpCommand.Build(Request(DownloadKind.Video, VideoQuality.Original), @"C:\temp\1", AllTools);

        Assert.Equal("bv*+ba/b", After(args, "-f"));
        Assert.DoesNotContain("-S", args);
        Assert.Equal("mkv", After(args, "--merge-output-format"));
    }

    [Fact]
    public void Without_ffmpeg_video_takes_a_ready_made_file()
    {
        var args = YtDlpCommand.Build(Request(DownloadKind.Video), @"C:\temp\1", NoTools);

        Assert.Equal("b[ext=mp4]/b", After(args, "-f"));
        Assert.DoesNotContain("--merge-output-format", args);
        Assert.DoesNotContain("--ffmpeg-location", args);
        Assert.DoesNotContain("--js-runtimes", args);
    }

    [Fact]
    public void Audio_is_converted_to_mp3_with_cover_when_ffmpeg_is_there()
    {
        var with = YtDlpCommand.Build(Request(DownloadKind.Audio), @"C:\temp\1", AllTools);
        var without = YtDlpCommand.Build(Request(DownloadKind.Audio), @"C:\temp\1", NoTools);

        Assert.Equal("ba/b", After(with, "-f"));
        Assert.Contains("-x", with);
        Assert.Equal("mp3", After(with, "--audio-format"));
        Assert.Equal("0", After(with, "--audio-quality"));
        Assert.Contains("--embed-thumbnail", with);
        Assert.DoesNotContain("--embed-thumbnail", without);
    }

    private static string After(IReadOnlyList<string> args, string option, int occurrence = 0)
    {
        int seen = 0;
        for (int i = 0; i < args.Count - 1; i++)
            if (args[i] == option && seen++ == occurrence) return args[i + 1];
        throw new Xunit.Sdk.XunitException($"{option} #{occurrence} not in the command");
    }

    // ---- reading the output (lines from a real yt-dlp 2026.11.23 run) ----

    [Fact]
    public void Reads_title_file_and_steps()
    {
        Assert.Equal(new TitleEvent("Big Buck Bunny 60fps 4K - Official Blender Foundation Short Film"),
            YtDlpOutput.Parse("PULSE|title|Big Buck Bunny 60fps 4K - Official Blender Foundation Short Film"));
        Assert.Equal(new FileEvent(@"C:\out\Big Buck Bunny | 4K.mp4"), YtDlpOutput.Parse(@"PULSE|file|C:\out\Big Buck Bunny | 4K.mp4"));
        Assert.Equal(new PostProcessEvent(false, "Merger"), YtDlpOutput.Parse("PULSE|pp|started|Merger"));
        Assert.Equal(new PostProcessEvent(true, "ExtractAudio"), YtDlpOutput.Parse("PULSE|pp|finished|ExtractAudio\r"));
    }

    [Fact]
    public void Reads_progress_with_missing_values()
    {
        var running = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse("PULSE|dl|downloading|1047552|30767611|NA|5509136.912186112|5|none"));
        Assert.Equal(new ProgressEvent(false, 1047552, 30767611, 5509136.912186112, 5, StreamPart.Audio), running);

        var stalled = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse("PULSE|dl|downloading|10136542|30767611|NA|NA|NA|none"));
        Assert.Null(stalled.BytesPerSecond);
        Assert.Null(stalled.EtaSeconds);

        var video = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse("PULSE|dl|finished|28207144|28207144|NA|15390707.336179761|NA|avc1.4D401F"));
        Assert.True(video.Finished);
        Assert.Equal(StreamPart.Video, video.Part);

        // Only an estimate of the size: that is used.
        var estimated = Assert.IsType<ProgressEvent>(YtDlpOutput.Parse("PULSE|dl|downloading|500|NA|2000.5|100|3|NA"));
        Assert.Equal(2000, estimated.Total);
        Assert.Equal(StreamPart.Unknown, estimated.Part);
    }

    [Fact]
    public void Errors_and_warnings_are_recognised_other_lines_ignored()
    {
        Assert.Equal(new ErrorEvent("[youtube] abc: Private video"), YtDlpOutput.Parse("ERROR: [youtube] abc: Private video"));
        Assert.Equal(new WarningEvent("Unknown codec iamf.001.001.Opus"), YtDlpOutput.Parse("WARNING: Unknown codec iamf.001.001.Opus"));
        Assert.Null(YtDlpOutput.Parse("[youtube] Extracting URL: https://youtu.be/x"));
        Assert.Null(YtDlpOutput.Parse("PULSE|dl|downloading|1|2"));
        Assert.Null(YtDlpOutput.Parse(""));
        Assert.Null(YtDlpOutput.Parse(null));
    }

    // ---- progress of a job ----

    [Fact]
    public void Video_progress_runs_through_both_streams_and_the_merge_without_going_back()
    {
        var job = new DownloadJob(1, Request(DownloadKind.Video), JobStatus.Downloading);
        var seen = new List<double>();
        foreach (var line in new[]
                 {
                     "PULSE|title|Big Buck Bunny",
                     "PULSE|dl|downloading|0|28207144|NA|NA|NA|avc1.4D401F",
                     "PULSE|dl|downloading|14103572|28207144|NA|1000000|14|avc1.4D401F",
                     "PULSE|dl|finished|28207144|28207144|NA|15390707.3|NA|avc1.4D401F",
                     "PULSE|dl|downloading|15383805|30767611|NA|1000000|15|none",
                     "PULSE|dl|downloading|100|NA|NA|NA|NA|none", // a restart of the counter must not move the bar back
                     "PULSE|dl|finished|30767611|30767611|NA|13350784.9|NA|none",
                     "PULSE|pp|started|Merger",
                     "PULSE|pp|finished|Merger",
                     "PULSE|pp|started|MoveFiles",
                     "PULSE|pp|finished|MoveFiles",
                     @"PULSE|file|C:\out\Big Buck Bunny.mp4",
                 })
        {
            job = JobProgress.Apply(job, YtDlpOutput.Parse(line)!);
            seen.Add(job.Progress);
        }

        Assert.Equal(seen.Order(), seen); // never backwards
        Assert.Equal(0.40, seen[2], 2);   // half the video stream
        Assert.Equal(0.80, seen[3], 2);   // the video stream done
        Assert.Equal(0.875, seen[4], 3);  // half the audio stream
        Assert.Equal(0.95, seen[7], 2);   // merging
        Assert.True(seen[^1] < 1);        // 100% only when yt-dlp has exited cleanly
        Assert.Equal("Big Buck Bunny", job.Title);
        Assert.Equal(@"C:\out\Big Buck Bunny.mp4", job.FilePath);
        Assert.Equal(JobStatus.Processing, job.Status);
        Assert.Equal("Áthelyezés", job.Stage);
    }

    [Fact]
    public void Stage_names_follow_the_stream()
    {
        var job = new DownloadJob(1, Request(DownloadKind.Video), JobStatus.Downloading);
        job = JobProgress.Apply(job, YtDlpOutput.Parse("PULSE|dl|downloading|10|100|NA|50|2|avc1.64001F")!);
        Assert.Equal("Videó letöltése", job.Stage);
        Assert.Equal(10, job.StagePercent);
        Assert.Equal(50, job.BytesPerSecond);
        Assert.Equal(2, job.EtaSeconds);

        job = JobProgress.Apply(job, YtDlpOutput.Parse("PULSE|dl|finished|100|100|NA|50|NA|avc1.64001F")!);
        Assert.Null(job.BytesPerSecond);
        job = JobProgress.Apply(job, YtDlpOutput.Parse("PULSE|dl|downloading|10|100|NA|50|2|none")!);
        Assert.Equal("Hang letöltése", job.Stage);

        var audio = new DownloadJob(2, Request(DownloadKind.Audio), JobStatus.Downloading);
        audio = JobProgress.Apply(audio, YtDlpOutput.Parse("PULSE|dl|downloading|50|100|NA|NA|NA|none")!);
        Assert.Equal("Letöltés", audio.Stage);
        Assert.Equal(0.425, audio.Progress, 3);
        audio = JobProgress.Apply(audio, YtDlpOutput.Parse("PULSE|pp|started|ExtractAudio")!);
        Assert.Equal("MP3-ra alakítás", audio.Stage);
        Assert.Equal(0.85, audio.Progress, 2);
        Assert.Null(audio.StagePercent);
    }

    [Fact]
    public void Error_messages_are_explained_in_hungarian()
    {
        Assert.Equal("Ez a videó privát.", JobProgress.ExplainError("[youtube] abc: Private video. Sign in if you've been granted access"));
        Assert.StartsWith("A videó nem érhető el", JobProgress.ExplainError("[youtube] BaW_jenozKc: Video unavailable. This video is not available"));
        Assert.StartsWith("Ez a link nem tölthető le", JobProgress.ExplainError("Unsupported URL: https://example.com/"));
        Assert.StartsWith("Ez a link nem tölthető le", JobProgress.ExplainError("'x' is not a valid URL. Set --default-search"));
        Assert.StartsWith("Ez a videó korhatáros", JobProgress.ExplainError("[youtube] abc: Sign in to confirm your age."));
        Assert.Equal("Ehhez FFmpeg kell, de nem található.", JobProgress.ExplainError("Postprocessing: ffmpeg not found. Please install"));
        Assert.Equal("Requested format is not available", JobProgress.ExplainError("[youtube] abc: Requested format is not available"));
        Assert.Equal("A yt-dlp hibával állt le.", JobProgress.ExplainError(null));
    }

    // ---- links ----

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=aqz-KE-bpKQ", "https://www.youtube.com/watch?v=aqz-KE-bpKQ")]
    [InlineData("nézd: https://youtu.be/aqz-KE-bpKQ?t=42 jó", "https://youtu.be/aqz-KE-bpKQ?t=42")]
    [InlineData("https://m.youtube.com/watch?feature=share&v=aqz-KE-bpKQ", "https://m.youtube.com/watch?feature=share&v=aqz-KE-bpKQ")]
    [InlineData("https://youtube.com/shorts/aqz-KE-bpKQ", "https://youtube.com/shorts/aqz-KE-bpKQ")]
    [InlineData("https://music.youtube.com/watch?v=aqz-KE-bpKQ&list=RD", "https://music.youtube.com/watch?v=aqz-KE-bpKQ&list=RD")]
    [InlineData("\"https://www.youtube.com/live/aqz-KE-bpKQ\"", "https://www.youtube.com/live/aqz-KE-bpKQ")]
    public void Finds_youtube_links_in_text(string text, string link) => Assert.Equal(link, VideoLinks.FindYouTube(text));

    [Theory]
    [InlineData("https://www.youtube.com/@BlenderStudio")]
    [InlineData("https://example.com/watch?v=aqz-KE-bpKQ")]
    [InlineData("just some text")]
    [InlineData(null)]
    public void Ignores_other_text(string? text) => Assert.Null(VideoLinks.FindYouTube(text));

    [Fact]
    public void Very_long_clipboard_text_is_not_searched() =>
        Assert.Null(VideoLinks.FindYouTube(new string('x', 10_001) + " https://youtu.be/aqz-KE-bpKQ"));

    [Theory]
    [InlineData("https://vimeo.com/76979871", true)]
    [InlineData(" http://youtu.be/aqz-KE-bpKQ ", true)]
    [InlineData("youtu.be/aqz-KE-bpKQ", false)]
    [InlineData("file:///C:/Windows/notepad.exe", false)]
    [InlineData("--exec calc", false)]
    [InlineData("", false)]
    public void Only_web_links_can_be_downloaded(string text, bool ok) => Assert.Equal(ok, VideoLinks.IsWebLink(text));

    // ---- TikTok and Instagram ----

    [Theory]
    [InlineData("nézd: https://www.tiktok.com/@some.user_1/video/7212345678901234567?is_from_webapp=1 jó",
        "https://www.tiktok.com/@some.user_1/video/7212345678901234567?is_from_webapp=1")]
    [InlineData("https://vm.tiktok.com/ZMabcDEF1/", "https://vm.tiktok.com/ZMabcDEF1/")]
    [InlineData("https://vt.tiktok.com/ZSxyz123/", "https://vt.tiktok.com/ZSxyz123/")]
    [InlineData("https://www.tiktok.com/t/ZTabc123/", "https://www.tiktok.com/t/ZTabc123/")]
    [InlineData("https://tiktok.com/@user/photo/7212345678901234567", "https://tiktok.com/@user/photo/7212345678901234567")]
    [InlineData("https://www.instagram.com/reel/C1a2B3c4D5e/?igsh=abc", "https://www.instagram.com/reel/C1a2B3c4D5e/?igsh=abc")]
    [InlineData("https://instagram.com/reels/C1a2B3c4D5e/", "https://instagram.com/reels/C1a2B3c4D5e/")]
    [InlineData("\"https://www.instagram.com/p/C1a2B3c4D5e/\"", "https://www.instagram.com/p/C1a2B3c4D5e/")]
    [InlineData("https://www.instagram.com/some.account/reel/C1a2B3c4D5e/", "https://www.instagram.com/some.account/reel/C1a2B3c4D5e/")]
    [InlineData("https://youtu.be/aqz-KE-bpKQ", "https://youtu.be/aqz-KE-bpKQ")]
    public void Finds_video_links_of_the_known_sites(string text, string link) => Assert.Equal(link, VideoLinks.FindVideo(text));

    [Theory]
    [InlineData("https://www.tiktok.com/@some.user")] // a profile, not a video
    [InlineData("https://www.instagram.com/some.account/")]
    [InlineData("https://www.instagram.com/explore/tags/cats/")]
    [InlineData("just some text")]
    [InlineData(null)]
    public void Profiles_and_other_text_are_not_video_links(string? text) => Assert.Null(VideoLinks.FindVideo(text));

    [Fact]
    public void The_earliest_video_link_in_the_text_wins()
    {
        const string text = "first https://vm.tiktok.com/ZMabcDEF1/ then https://youtu.be/aqz-KE-bpKQ";
        Assert.Equal("https://vm.tiktok.com/ZMabcDEF1/", VideoLinks.FindVideo(text));
    }

    [Theory]
    [InlineData("https://www.youtube.com/watch?v=aqz-KE-bpKQ", VideoSite.YouTube)]
    [InlineData("https://youtu.be/aqz-KE-bpKQ", VideoSite.YouTube)]
    [InlineData("https://music.youtube.com/watch?v=aqz-KE-bpKQ", VideoSite.YouTube)]
    [InlineData("https://vm.tiktok.com/ZMabcDEF1/", VideoSite.TikTok)]
    [InlineData("https://www.tiktok.com/@u/video/1", VideoSite.TikTok)]
    [InlineData("https://www.instagram.com/reel/C1a2B3c4D5e/", VideoSite.Instagram)]
    [InlineData("https://vimeo.com/76979871", VideoSite.Other)]
    [InlineData("https://notyoutube.com/watch?v=aqz-KE-bpKQ", VideoSite.Other)]
    [InlineData("not a link", VideoSite.Other)]
    public void Knows_the_site_by_its_host(string url, VideoSite site) => Assert.Equal(site, VideoLinks.SiteOf(url));

    [Theory]
    [InlineData("https://tiktok.com/@u/video/7212345678901234567?lang=hu", "https://www.tiktok.com/@u/video/7212345678901234567?lang=hu")]
    [InlineData("https://m.tiktok.com/@u/video/7212345678901234567", "https://www.tiktok.com/@u/video/7212345678901234567")]
    [InlineData("https://www.tiktok.com/@u/video/7212345678901234567", "https://www.tiktok.com/@u/video/7212345678901234567")]
    [InlineData("https://vm.tiktok.com/ZMabcDEF1/", "https://vm.tiktok.com/ZMabcDEF1/")]
    [InlineData(" https://www.instagram.com/reel/C1a2B3c4D5e/ ", "https://www.instagram.com/reel/C1a2B3c4D5e/")]
    [InlineData("--exec=calc", "--exec=calc")]
    public void TikTok_links_get_the_host_yt_dlp_expects(string url, string expected) => Assert.Equal(expected, VideoLinks.Normalize(url));

    [Fact]
    public void Tiktok_and_instagram_files_are_named_after_the_account_and_the_post()
    {
        var tikTok = YtDlpCommand.Build(Request(DownloadKind.Video) with { Url = "https://tiktok.com/@u/video/7212345678901234567" }, @"C:\temp\1", AllTools);
        Assert.Equal("%(uploader,creator|TikTok)s - %(title).60s [%(id)s].%(ext)s", After(tikTok, "-o"));
        Assert.Equal("https://www.tiktok.com/@u/video/7212345678901234567", tikTok[^1]);

        var instagram = YtDlpCommand.Build(Request(DownloadKind.Audio) with { Url = "https://www.instagram.com/reel/C1a2B3c4D5e/" }, @"C:\temp\1", AllTools);
        Assert.StartsWith("%(channel,uploader_id,uploader|Instagram)s - ", After(instagram, "-o"));

        var youTube = YtDlpCommand.Build(Request(DownloadKind.Video), @"C:\temp\1", AllTools);
        Assert.Equal("%(title)s.%(ext)s", After(youTube, "-o"));
    }

    [Fact]
    public void Instagram_never_falls_back_to_a_file_without_sound()
    {
        var instagram = Request(DownloadKind.Video) with { Url = "https://www.instagram.com/reel/C1a2B3c4D5e/" };
        Assert.Equal("bv*+ba/b[acodec!=none]", After(YtDlpCommand.Build(instagram, @"C:\temp\1", AllTools), "-f"));
        Assert.Equal("bv*+ba/b[acodec!=none]", After(YtDlpCommand.Build(instagram with { Quality = VideoQuality.Original }, @"C:\temp\1", AllTools), "-f"));
        Assert.Equal("b[ext=mp4][acodec!=none]/b[acodec!=none]", After(YtDlpCommand.Build(instagram, @"C:\temp\1", NoTools), "-f"));
        Assert.Equal("ba/b[acodec!=none]", After(YtDlpCommand.Build(instagram with { Kind = DownloadKind.Audio }, @"C:\temp\1", AllTools), "-f"));

        // Other sites keep their plain fallbacks.
        Assert.Equal("bv*+ba/b", After(YtDlpCommand.Build(Request(DownloadKind.Video), @"C:\temp\1", AllTools), "-f"));
    }

    [Fact]
    public void A_login_goes_to_yt_dlp_only_when_given()
    {
        var with = YtDlpCommand.Build(Request(DownloadKind.Video) with { Url = "https://www.instagram.com/reel/C1a2B3c4D5e/" },
            @"C:\temp\1", AllTools, @"C:\temp\1\cookies.txt");
        Assert.Equal(@"C:\temp\1\cookies.txt", After(with, "--cookies"));
        Assert.DoesNotContain("--cookies", YtDlpCommand.Build(Request(DownloadKind.Video), @"C:\temp\1", AllTools));
    }

    // ---- the Instagram login (cookies.txt) ----

    private const string CookiesTxt =
        "# Netscape HTTP Cookie File\r\n" +
        "# This file was generated by an extension\r\n" +
        "\r\n" +
        ".instagram.com\tTRUE\t/\tTRUE\t1830000000\tcsrftoken\tabc123\r\n" +
        "#HttpOnly_.instagram.com\tTRUE\t/\tTRUE\t1830000000\tsessionid\t12345%3Asecret%3A27\r\n" +
        "www.instagram.com\tFALSE\t/\tTRUE\t0\tig_nrcb\t1\r\n" +
        ".google.com\tTRUE\t/\tTRUE\t1830000000\tSID\tother-site-login\r\n" +
        "#HttpOnly_.notinstagram.com\tTRUE\t/\tTRUE\t1830000000\tsessionid\tfake\r\n" +
        "garbage line\r\n";

    [Fact]
    public void Only_the_instagram_cookies_are_kept()
    {
        var login = InstagramCookies.Parse(CookiesTxt)!;

        Assert.Equal(3, login.Count);
        Assert.True(login.HasSession);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1830000000), login.SessionExpires);
        Assert.StartsWith(InstagramCookies.Header + "\n", login.Text);
        Assert.Contains("#HttpOnly_.instagram.com\tTRUE\t/\tTRUE\t1830000000\tsessionid\t12345%3Asecret%3A27", login.Text);
        Assert.DoesNotContain("google", login.Text);
        Assert.DoesNotContain("notinstagram", login.Text);
        Assert.DoesNotContain("\r", login.Text);
    }

    [Fact]
    public void Cookies_without_a_session_are_recognised()
    {
        var login = InstagramCookies.Parse(".instagram.com\tTRUE\t/\tTRUE\t1830000000\tcsrftoken\tabc123\n")!;
        Assert.False(login.HasSession);
        Assert.Null(login.SessionExpires);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("[{\"domain\": \".instagram.com\", \"name\": \"sessionid\"}]")] // a JSON export: not this format
    [InlineData(".google.com\tTRUE\t/\tTRUE\t1830000000\tSID\tx\n")]
    public void Files_without_instagram_cookies_give_nothing(string? text) => Assert.Null(InstagramCookies.Parse(text));

    [Theory]
    [InlineData("instagram.com", true)]
    [InlineData(".instagram.com", true)]
    [InlineData("www.instagram.com", true)]
    [InlineData("i.instagram.com", true)]
    [InlineData("notinstagram.com", false)]
    [InlineData("instagram.com.evil.example", false)]
    public void Knows_instagram_cookie_domains(string domain, bool ok) => Assert.Equal(ok, InstagramCookies.IsInstagram(domain));

    [Fact]
    public void Tiktok_and_instagram_errors_are_explained_in_hungarian()
    {
        Assert.StartsWith("Az Instagram ezt a videót hang nélkül adta ki", JobProgress.ExplainError(
            "[Instagram] C1a2B3c4D5e: Requested format is not available. Use --list-formats for a list of available formats"));
        Assert.StartsWith("Ezt az Instagram csak bejelentkezve adja ki", JobProgress.ExplainError(
            "[Instagram] C1a2B3c4D5e: Requested content is not available, rate-limit reached or login required. Use --cookies, --cookies-from-browser, --username and --password, --netrc-cmd, or --netrc (instagram) to provide account credentials"));
        Assert.StartsWith("Ezt az Instagram csak bejelentkezve adja ki", JobProgress.ExplainError(
            "[Instagram] C1a2B3c4D5e: Instagram sent an empty media response. Check if this post is accessible in your browser without being logged-in."));
        Assert.Equal("Ebben a posztban nincs videó (például csak képekből áll).", JobProgress.ExplainError("[Instagram] C1a2B3c4D5e: There is no video in this post"));
        Assert.StartsWith("Ez a TikTok-poszt képekből áll", JobProgress.ExplainError("Unsupported URL: https://www.tiktok.com/@u/photo/7212345678901234567"));
        Assert.StartsWith("Ez a TikTok-videó korhatáros", JobProgress.ExplainError(
            "[TikTok] 7212345678901234567: This post may not be comfortable for some audiences. Log in for access. Use --cookies-from-browser or --cookies for the authentication."));
        Assert.Equal("Ez a TikTok-videó privát.", JobProgress.ExplainError(
            "[TikTok] 7212345678901234567: You do not have permission to view this post. Log into an account that has access."));
        Assert.StartsWith("A TikTok erről az internetkapcsolatról", JobProgress.ExplainError("[TikTok] 7212345678901234567: Your IP address is blocked from accessing this post"));
        Assert.StartsWith("A YouTube gépi letöltésnek nézte", JobProgress.ExplainError(
            "[youtube] aqz-KE-bpKQ: Sign in to confirm you're not a bot. Use --cookies-from-browser or --cookies for the authentication."));
        Assert.StartsWith("Ezt az oldal csak bejelentkezve adja ki", JobProgress.ExplainError("[vimeo] 1: This video requires login. Use --cookies-from-browser or --cookies for the authentication."));
    }

    private const string Instagram401 = "[Instagram] C1a2B3c4D5e: Video info extraction failed: HTTP Error 401: Unauthorized";

    [Fact]
    public void A_rejected_instagram_login_says_to_load_new_cookies()
    {
        // Instagram answers 401 to the cookies that were sent...
        Assert.Equal(JobProgress.InstagramLoginRejected, JobProgress.ExplainFailure(Instagram401, usedLogin: true, loginRejected: false));
        // ...or yt-dlp warned that they are no longer valid, whatever the error was.
        Assert.Equal(JobProgress.InstagramLoginRejected, JobProgress.ExplainFailure("[Instagram] C1a2B3c4D5e: Requested format is not available", usedLogin: true, loginRejected: true));
        // Without a login a 401 means the post needs one.
        Assert.StartsWith("Ezt az Instagram csak bejelentkezve adja ki", JobProgress.ExplainFailure(Instagram401, usedLogin: false, loginRejected: false));
        // Other sites and other errors go through ExplainError.
        Assert.Equal("Ez a videó privát.", JobProgress.ExplainFailure("[youtube] abc: Private video. Sign in", usedLogin: true, loginRejected: false));
        Assert.Equal("A yt-dlp hibával állt le.", JobProgress.ExplainFailure(null, usedLogin: true, loginRejected: false));
    }

    // ---- checksum list of a release ----

    [Fact]
    public void Finds_the_checksum_of_the_exe()
    {
        const string sums =
            "e8665ed64d6b9172773e812f891fb707a0cb1ee8d9ef4fc1acb00cabee4c5256  yt-dlp\n" +
            "622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c  yt-dlp.exe\n" +
            "8f757547e94c723415fd82bb5da857d8e1b24be2e34218890dfaac134907723e  yt-dlp.tar.gz\n";

        Assert.Equal("622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c", Sha256Sums.Find(sums, "yt-dlp.exe"));
        Assert.Equal("622ed48023cac1daa52a3bf3a6ac38f03514de214b5f0fa069389fd0f6d17e5c",
            Sha256Sums.Find("622ED48023CAC1DAA52A3BF3A6AC38F03514DE214B5F0FA069389FD0F6D17E5C *yt-dlp.exe\r\n", "yt-dlp.exe"));
        Assert.Null(Sha256Sums.Find(sums, "yt-dlp_x86.exe"));
        Assert.Null(Sha256Sums.Find("not-a-hash  yt-dlp.exe", "yt-dlp.exe"));
    }

    // ---- settings ----

    [Fact]
    public void Toolbar_is_on_by_default_and_downloads_go_to_downloads()
    {
        var s = PulseSettings.Default;

        Assert.True(s.ToolsWidget.Enabled);
        Assert.Equal(WidgetSide.BesideStart, s.ToolsWidget.Side);
        Assert.Contains("\"side\": \"besideStart\"", SettingsStore.Serialize(s));
        Assert.Contains(WidgetIds.Tools, WidgetIds.All);
        Assert.Same(s.ToolsWidget, s.Widget(WidgetIds.Tools));
        Assert.Null(s.YouTube.Folder);
        Assert.Equal(DownloadKind.Video, s.YouTube.Kind);
        Assert.Equal(VideoQuality.Mp4Best, s.YouTube.Quality);
    }

    [Fact]
    public void YouTube_choices_round_trip_and_bad_values_fall_back()
    {
        var s = PulseSettings.Default with
        {
            YouTube = new YouTubeSettings { Folder = @"D:\Zene", Kind = DownloadKind.Audio, Quality = VideoQuality.Mp4720 },
        };
        string json = SettingsStore.Serialize(s);
        Assert.Contains("\"audio\"", json);
        Assert.Contains("\"mp4720\"", json);
        Assert.Equal(s.YouTube, SettingsStore.Deserialize(json).YouTube);

        var odd = new YouTubeSettings { Folder = "   ", Kind = (DownloadKind)7, Quality = (VideoQuality)9 }.Normalized();
        Assert.Equal(new YouTubeSettings(), odd);
    }

    [Fact]
    public void Turning_the_toolbar_off_changes_the_taskbar()
    {
        var s = PulseSettings.Default;
        var off = s with { ToolsWidget = s.ToolsWidget with { Enabled = false } };
        var folder = s with { YouTube = s.YouTube with { Folder = @"D:\x" } };

        Assert.True(off.AffectsTaskbar(s));
        Assert.False(folder.AffectsTaskbar(s));
    }
}
