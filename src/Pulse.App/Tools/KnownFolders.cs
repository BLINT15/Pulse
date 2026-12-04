using System.IO;
using System.Runtime.InteropServices;

namespace Pulse.App.Tools;

/// <summary>Windows folders that .NET's SpecialFolder does not list.</summary>
internal static partial class KnownFolders
{
    private static readonly Guid DownloadsId = new("374DE290-123F-4565-9164-39C4925E467B");

    /// <summary>The user's Downloads folder (it may have been moved, e.g. to another drive).</summary>
    public static string Downloads { get; } = Resolve(DownloadsId)
        ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");

    private static string? Resolve(Guid id)
    {
        try
        {
            if (SHGetKnownFolderPath(id, 0, 0, out nint path) != 0) return null;
            try { return Marshal.PtrToStringUni(path); }
            finally { Marshal.FreeCoTaskMem(path); }
        }
        catch
        {
            return null;
        }
    }

    [LibraryImport("shell32.dll")]
    private static partial int SHGetKnownFolderPath(in Guid id, uint flags, nint token, out nint path);
}
