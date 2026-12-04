using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Pulse.Media;

public enum PlaybackState { Stopped, Paused, Playing, Changing }

/// <summary>
/// What is playing right now, as reported by an app through the system media transport
/// controls. Immutable; <see cref="Cover"/> is frozen, so any thread may use it.
/// </summary>
public sealed record MediaSnapshot(
    string SourceAppId,
    string AppName,
    string Title,
    string Artist,
    string Album,
    BitmapSource? Cover,
    Color? Accent,
    PlaybackState State,
    bool CanPlayPause,
    bool CanNext,
    bool CanPrevious,
    bool CanSeek,
    TimeSpan Position,
    TimeSpan Duration,
    DateTimeOffset PositionUpdatedAt,
    double PlaybackRate)
{
    public bool IsPlaying => State == PlaybackState.Playing;

    public bool HasTimeline => Duration > TimeSpan.Zero;

    /// <summary>Position extrapolated to <paramref name="now"/> (apps report it only now and then).</summary>
    public TimeSpan PositionAt(DateTimeOffset now)
    {
        if (!HasTimeline) return TimeSpan.Zero;
        var position = Position;
        if (IsPlaying && PositionUpdatedAt != default)
        {
            var elapsed = now - PositionUpdatedAt;
            if (elapsed > TimeSpan.Zero) position += TimeSpan.FromTicks((long)(elapsed.Ticks * PlaybackRate));
        }
        return position < TimeSpan.Zero ? TimeSpan.Zero : position > Duration ? Duration : position;
    }

    /// <summary>"Title – Artist" style one-liner for logs.</summary>
    public string Describe() =>
        $"{State} '{Title}' by '{Artist}' [{AppName}] {Format(PositionAt(DateTimeOffset.Now))}/{Format(Duration)}" +
        $" cover={(Cover is null ? "none" : $"{Cover.PixelWidth}x{Cover.PixelHeight}")}" +
        $" accent={(Accent is { } a ? $"#{a.R:X2}{a.G:X2}{a.B:X2}" : "none")}" +
        $" controls={(CanPrevious ? "prev " : "")}{(CanPlayPause ? "play " : "")}{(CanNext ? "next " : "")}{(CanSeek ? "seek" : "")}";

    public static string Format(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{(int)t.TotalMinutes}:{t.Seconds:00}";
}
