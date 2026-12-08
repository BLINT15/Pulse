using System.Text.RegularExpressions;

namespace Pulse.Core.Tools.YouTube;

/// <summary>The sites the downloader knows by name; any other web link goes to yt-dlp as it is.</summary>
public enum VideoSite { Other, YouTube, TikTok, Instagram }

/// <summary>Recognises video links, e.g. to fill the link box from the clipboard.</summary>
public static partial class VideoLinks
{
    [GeneratedRegex(@"https?://(?:www\.|m\.|music\.)?(?:youtube\.com/(?:watch\?\S*?v=|shorts/|live/|embed/)|youtu\.be/)[\w-]{11}[^\s""'<>]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeLink();

    // A video or photo post (the photo ones get a clear message instead of "unsupported"), and the
    // short links the app shares (vm.tiktok.com/…, www.tiktok.com/t/…).
    [GeneratedRegex(@"https?://(?:(?:www\.|m\.)?tiktok\.com/(?:@[\w.-]+/(?:video|photo)/\d+|t/\w+)|(?:vm|vt)\.tiktok\.com/\w+)[^\s""'<>]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TikTokLink();

    // Reels, posts and IGTV, with or without the account in front (instagram.com/name/reel/…).
    [GeneratedRegex(@"https?://(?:www\.)?instagram\.com/(?:[\w.]+/)?(?:reels?|p|tv)/[\w-]+[^\s""'<>]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InstagramLink();

    /// <summary>The first YouTube video link in the text, or null.</summary>
    public static string? FindYouTube(string? text) => First(text, YouTubeLink());

    /// <summary>The first YouTube, TikTok or Instagram video link in the text (the earliest one), or null.</summary>
    public static string? FindVideo(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 10_000) return null;
        Match? best = null;
        foreach (var regex in (Regex[])[YouTubeLink(), TikTokLink(), InstagramLink()])
        {
            var match = regex.Match(text);
            if (match.Success && (best is null || match.Index < best.Index)) best = match;
        }
        return best?.Value;
    }

    /// <summary>An absolute http(s) link: yt-dlp knows many sites besides YouTube, so any web link may be tried.</summary>
    public static bool IsWebLink(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);

    /// <summary>Which known site the link points to, by its host.</summary>
    public static VideoSite SiteOf(string? url)
    {
        if (!Uri.TryCreate(url?.Trim(), UriKind.Absolute, out var uri)) return VideoSite.Other;
        string host = uri.Host.ToLowerInvariant();
        bool Is(string domain) => host == domain || host.EndsWith("." + domain, StringComparison.Ordinal);
        if (Is("youtube.com") || Is("youtu.be")) return VideoSite.YouTube;
        if (Is("tiktok.com")) return VideoSite.TikTok;
        if (Is("instagram.com")) return VideoSite.Instagram;
        return VideoSite.Other;
    }

    /// <summary>
    /// The link as yt-dlp expects it. yt-dlp takes TikTok videos only from www.tiktok.com, while
    /// shared links also come as tiktok.com/… or m.tiktok.com/…; everything else is left alone.
    /// </summary>
    public static string Normalize(string url)
    {
        string trimmed = url.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)) return trimmed;
        string host = uri.Host.ToLowerInvariant();
        if (host is not ("tiktok.com" or "m.tiktok.com")) return trimmed;
        return new UriBuilder(uri) { Host = "www.tiktok.com", Port = -1 }.Uri.AbsoluteUri;
    }

    private static string? First(string? text, Regex regex)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 10_000) return null;
        var match = regex.Match(text);
        return match.Success ? match.Value : null;
    }
}
