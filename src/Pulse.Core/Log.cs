using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading.Channels;

namespace Pulse.Core;

public enum LogLevel { Debug, Info, Warn, Error }

/// <summary>
/// Minimal, non-blocking file logger. Callers only enqueue; a background task writes.
/// This matters because the taskbar UI thread must never wait on disk I/O.
/// </summary>
public static class Log
{
    private const int RecentMax = 400;

    private static readonly Channel<string> Queue =
        Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });

    private static readonly ConcurrentQueue<string> Recent = new();
    private static readonly UTF8Encoding Utf8NoBom = new(false);
    private static Task? _writer;

    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    public static string? LogDirectory { get; private set; }

    /// <summary>Raised on the log writer thread after a line is persisted.</summary>
    public static event Action<string>? LineWritten;

    public static void Start(string directory)
    {
        if (_writer is not null) return;
        LogDirectory = directory;
        Directory.CreateDirectory(directory);
        _writer = Task.Run(WriteLoopAsync);
    }

    public static void Debug(string message) => Write(LogLevel.Debug, message);
    public static void Info(string message) => Write(LogLevel.Info, message);
    public static void Warn(string message) => Write(LogLevel.Warn, message);

    public static void Error(string message, Exception? ex = null) =>
        Write(LogLevel.Error, ex is null ? message : $"{message} | {ex.GetType().Name}: {ex.Message}{Environment.NewLine}{ex.StackTrace}");

    public static void Write(LogLevel level, string message)
    {
        if (level < MinimumLevel) return;
        var thread = Thread.CurrentThread.Name ?? $"t{Environment.CurrentManagedThreadId}";
        var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {LevelTag(level)} [{thread}] {message}";
        Queue.Writer.TryWrite(line);
    }

    public static IReadOnlyList<string> RecentLines() => Recent.ToArray();

    public static void Shutdown(TimeSpan timeout)
    {
        Queue.Writer.TryComplete();
        try { _writer?.Wait(timeout); } catch { /* best effort */ }
    }

    private static string LevelTag(LogLevel level) => level switch
    {
        LogLevel.Debug => "DBG",
        LogLevel.Info => "INF",
        LogLevel.Warn => "WRN",
        _ => "ERR",
    };

    private static async Task WriteLoopAsync()
    {
        var reader = Queue.Reader;
        while (await reader.WaitToReadAsync().ConfigureAwait(false))
        {
            try
            {
                var path = Path.Combine(LogDirectory!, $"pulse-{DateTime.Now:yyyyMMdd}.log");
                await using var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
                await using var writer = new StreamWriter(stream, Utf8NoBom);
                while (reader.TryRead(out var line))
                {
                    await writer.WriteLineAsync(line).ConfigureAwait(false);
                    Recent.Enqueue(line);
                    while (Recent.Count > RecentMax) Recent.TryDequeue(out _);
                    try { LineWritten?.Invoke(line); } catch { /* subscriber bugs must not kill logging */ }
                }
            }
            catch
            {
                // Disk problems must never crash the app; drop the batch and retry later.
                await Task.Delay(500).ConfigureAwait(false);
            }
        }
    }
}
