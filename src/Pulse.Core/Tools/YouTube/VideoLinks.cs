using System.Text.RegularExpressions;

namespace Pulse.Core.Tools.YouTube;

/// <summary>Recognises video links, e.g. to fill the link box from the clipboard.</summary>
public static partial class VideoLinks
{
    [GeneratedRegex(@"https?://(?:www\.|m\.|music\.)?(?:youtube\.com/(?:watch\?\S*?v=|shorts/|live/|embed/)|youtu\.be/)[\w-]{11}[^\s""'<>]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex YouTubeLink();

    /// <summary>The first YouTube video link in the text, or null.</summary>
    public static string? FindYouTube(string? text)
    {
        if (string.IsNullOrEmpty(text) || text.Length > 10_000) return null;
        var match = YouTubeLink().Match(text);
        return match.Success ? match.Value : null;
    }

    /// <summary>An absolute http(s) link: yt-dlp knows many sites besides YouTube, so any web link may be tried.</summary>
    public static bool IsWebLink(string? text) =>
        Uri.TryCreate(text?.Trim(), UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttps || uri.Scheme == Uri.UriSchemeHttp);
}
