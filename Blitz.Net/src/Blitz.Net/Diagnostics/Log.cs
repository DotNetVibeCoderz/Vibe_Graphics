namespace Blitz.Net.Diagnostics;

/// <summary>Severity of a <see cref="LogEntry"/>.</summary>
public enum LogLevel : byte
{
    Trace,
    Debug,
    Info,
    Warning,
    Error,
}

/// <summary>One message written through <see cref="Log"/>.</summary>
/// <param name="Timestamp">Local time the entry was written.</param>
/// <param name="Level">Severity.</param>
/// <param name="Category">Short source tag such as "engine", "editor" or "script".</param>
/// <param name="Message">The text.</param>
public readonly record struct LogEntry(DateTime Timestamp, LogLevel Level, string Category, string Message);

/// <summary>Receives log entries. Implementations must be thread safe: entries can arrive from any thread.</summary>
public interface ILogSink
{
    void Write(in LogEntry entry);
}

/// <summary>
/// A minimal engine log: levels, categories and pluggable sinks. With no sinks attached, logging is a level
/// check and nothing else, so it is safe to leave calls in shipping code. The editor's console is a sink.
/// </summary>
public static class Log
{
    private static readonly object Gate = new();
    private static ILogSink[] _sinks = [];

    /// <summary>Entries below this level are dropped before formatting reaches any sink.</summary>
    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    /// <summary>The sinks currently attached (a snapshot).</summary>
    public static IReadOnlyList<ILogSink> Sinks => _sinks;

    /// <summary>Attaches a sink. The sink array is copied on write, so writing never takes a lock.</summary>
    public static void AddSink(ILogSink sink)
    {
        ArgumentNullException.ThrowIfNull(sink);
        lock (Gate) _sinks = [.. _sinks, sink];
    }

    /// <summary>Detaches a sink added with <see cref="AddSink(ILogSink)"/>.</summary>
    public static void RemoveSink(ILogSink sink)
    {
        lock (Gate) _sinks = Array.FindAll(_sinks, s => !ReferenceEquals(s, sink));
    }

    /// <summary>Attaches a sink built from a delegate; dispose the result to detach it.</summary>
    public static IDisposable AddSink(Action<LogEntry> write)
    {
        var sink = new DelegateSink(write);
        AddSink(sink);
        return sink;
    }

    /// <summary>True when an entry at <paramref name="level"/> would reach at least one sink. Check it before building expensive messages.</summary>
    public static bool IsEnabled(LogLevel level) => level >= MinimumLevel && _sinks.Length > 0;

    public static void Write(LogLevel level, string category, string message)
    {
        if (!IsEnabled(level)) return;
        var entry = new LogEntry(DateTime.Now, level, category, message);
        foreach (var s in _sinks)
        {
            try { s.Write(entry); }
            catch { /* a broken sink must never take the game down */ }
        }
    }

    public static void Trace(string message, string category = "engine") => Write(LogLevel.Trace, category, message);
    public static void Debug(string message, string category = "engine") => Write(LogLevel.Debug, category, message);
    public static void Info(string message, string category = "engine") => Write(LogLevel.Info, category, message);
    public static void Warn(string message, string category = "engine") => Write(LogLevel.Warning, category, message);
    public static void Error(string message, string category = "engine") => Write(LogLevel.Error, category, message);

    /// <summary>Logs an exception as an error, with an optional context message.</summary>
    public static void Error(Exception exception, string? message = null, string category = "engine") =>
        Write(LogLevel.Error, category, message == null ? exception.ToString() : message + Environment.NewLine + exception);

    private sealed class DelegateSink(Action<LogEntry> write) : ILogSink, IDisposable
    {
        public void Write(in LogEntry entry) => write(entry);
        public void Dispose() => RemoveSink(this);
    }
}
