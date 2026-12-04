namespace Pulse.Core.Tools;

/// <summary>
/// A tool's work in progress, for the toolbar widget on the taskbar (a progress ring around its
/// icon). Implementations raise <see cref="ProgressChanged"/> on any thread.
/// </summary>
public interface IToolProgress
{
    event Action? ProgressChanged;

    /// <summary>0..1 while something runs, null when idle.</summary>
    double? OverallProgress { get; }
}
