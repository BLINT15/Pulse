namespace Pulse.Core.Tools.YouTube;

/// <summary>What was kept from a cookies.txt: the instagram.com lines only.</summary>
/// <param name="Text">A Netscape cookie file with just those lines, ready for yt-dlp's --cookies.</param>
/// <param name="HasSession">A logged-in session is among them (the "sessionid" cookie).</param>
/// <param name="SessionExpires">When that session cookie runs out; null for none or a browser-session cookie.</param>
public sealed record InstagramLogin(string Text, int Count, bool HasSession, DateTimeOffset? SessionExpires);

/// <summary>
/// The Instagram login of the downloader: cookies exported from the user's browser as cookies.txt
/// (Netscape format). Only the instagram.com cookies are kept, so whatever else the file holds
/// (other sites' logins) is never stored or handed on. Pure; the caller stores the text encrypted.
/// </summary>
public static class InstagramCookies
{
    public const string Header = "# Netscape HTTP Cookie File";
    private const string HttpOnlyPrefix = "#HttpOnly_";

    /// <summary>Reads a cookies.txt; null when it has no instagram.com cookie (or is not that format).</summary>
    public static InstagramLogin? Parse(string? fileText)
    {
        if (string.IsNullOrEmpty(fileText)) return null;
        var kept = new List<string>();
        bool session = false;
        DateTimeOffset? expires = null;
        foreach (var raw in fileText.Split('\n'))
        {
            string line = raw.TrimEnd('\r');
            // "#HttpOnly_" marks an HttpOnly cookie; every other line starting with # is a comment.
            string body = line.StartsWith(HttpOnlyPrefix, StringComparison.Ordinal) ? line[HttpOnlyPrefix.Length..] : line;
            if (body.Length == 0 || body.StartsWith('#')) continue;
            var f = body.Split('\t');
            if (f.Length < 7 || !IsInstagram(f[0])) continue;
            kept.Add(line);
            if (f[5] == "sessionid" && f[6].Length > 0)
            {
                session = true;
                expires = long.TryParse(f[4], out long unix) && unix > 0 ? DateTimeOffset.FromUnixTimeSeconds(unix) : null;
            }
        }
        if (kept.Count == 0) return null;
        return new InstagramLogin(Header + "\n" + string.Join("\n", kept) + "\n", kept.Count, session, expires);
    }

    /// <summary>A cookie domain of Instagram itself ("instagram.com", ".instagram.com", "www.instagram.com").</summary>
    public static bool IsInstagram(string domain)
    {
        string d = domain.Trim().TrimStart('.').ToLowerInvariant();
        return d == "instagram.com" || d.EndsWith(".instagram.com", StringComparison.Ordinal);
    }
}
