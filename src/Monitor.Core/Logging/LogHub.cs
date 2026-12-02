using System.Collections.Concurrent;

namespace LMonitor.Core.Logging;

public enum LogLevel
{
    Debug = 0,
    Info = 1,
    Warn = 2,
    Error = 3,
}

public sealed record LogEntry(DateTimeOffset Time, LogLevel Level, string Category, string Message)
{
    public string Format() => $"{Time:HH:mm:ss.fff} [{Level.ToString().ToUpperInvariant(),-5}] {Category}: {Message}";
}

public interface ILogSink
{
    void Log(LogLevel level, string category, string message);
}

public static class LogSinkExtensions
{
    public static void Debug(this ILogSink sink, string category, string message) => sink.Log(LogLevel.Debug, category, message);
    public static void Info(this ILogSink sink, string category, string message) => sink.Log(LogLevel.Info, category, message);
    public static void Warn(this ILogSink sink, string category, string message) => sink.Log(LogLevel.Warn, category, message);
    public static void Error(this ILogSink sink, string category, string message) => sink.Log(LogLevel.Error, category, message);
}

/// <summary>有界内存日志（供 UI 日志面板 / CLI stderr 使用）。</summary>
public sealed class LogHub : ILogSink
{
    private readonly object _gate = new();
    private readonly Queue<LogEntry> _entries = new();
    private readonly int _capacity;

    public LogHub(int capacity = 4000) => _capacity = capacity;

    public event Action<LogEntry>? EntryAdded;

    public void Log(LogLevel level, string category, string message)
    {
        var trimmed = message.Length > 4000 ? message[..4000] + "…" : message;
        var entry = new LogEntry(DateTimeOffset.Now, level, category, trimmed);
        lock (_gate)
        {
            _entries.Enqueue(entry);
            while (_entries.Count > _capacity) _entries.Dequeue();
        }
        try { EntryAdded?.Invoke(entry); } catch { /* 日志监听器异常不影响采集 */ }
    }

    public void Debug(string category, string message) => Log(LogLevel.Debug, category, message);
    public void Info(string category, string message) => Log(LogLevel.Info, category, message);
    public void Warn(string category, string message) => Log(LogLevel.Warn, category, message);
    public void Error(string category, string message) => Log(LogLevel.Error, category, message);

    public IReadOnlyList<LogEntry> Snapshot()
    {
        lock (_gate) return _entries.ToArray();
    }
}

/// <summary>简单文件日志，便于打包后排查问题。</summary>
public sealed class FileLogSink : ILogSink
{
    private readonly object _gate = new();
    private readonly string _path;

    public FileLogSink(string path)
    {
        _path = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    }

    public void Log(LogLevel level, string category, string message)
    {
        try
        {
            lock (_gate)
            {
                var entry = new LogEntry(DateTimeOffset.Now, level, category, message);
                File.AppendAllText(_path, entry.Format() + Environment.NewLine);
            }
        }
        catch
        {
            // 文件日志失败不影响主流程
        }
    }
}

public sealed class CompositeLogSink : ILogSink
{
    private readonly IReadOnlyList<ILogSink> _sinks;
    public CompositeLogSink(params ILogSink[] sinks) => _sinks = sinks;
    public void Log(LogLevel level, string category, string message)
    {
        foreach (var s in _sinks) s.Log(level, category, message);
    }
}
