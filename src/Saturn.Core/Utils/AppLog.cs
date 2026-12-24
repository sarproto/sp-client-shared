using System.Collections.Concurrent;
using System.Text;
using Saturn.Core.Models;
using Saturn.Core.Platform;

namespace Saturn.Core.Utils;

/// <summary>Thread-safe application-wide log with a bounded in-memory buffer and a rotating file.</summary>
public static class AppLog
{
    private const int MaxMemoryEntries = 5000;
    private const long MaxFileBytes = 4 * 1024 * 1024;
    private const int MaxFiles = 4;

    private static readonly object FileLock = new();
    private static readonly LinkedList<LogEntry> Buffer = new();
    private static readonly ConcurrentQueue<LogEntry> Pending = new();
    private static readonly Timer FlushTimer;
    private static IAppPaths? _paths;
    private static bool _started;

    public static event Action<LogEntry>? EntryAdded;

    public static LogLevel MinimumLevel { get; set; } = LogLevel.Info;

    static AppLog()
    {
        FlushTimer = new Timer(_ => FlushToFile(), null, 1000, 1000);
        AppDomain.CurrentDomain.ProcessExit += (_, _) => FlushToFile();
    }

    /// <summary>Sets the host-provided storage locations. Without it the log stays in memory only.</summary>
    public static void Configure(IAppPaths paths) => _paths = paths;

    public static void Start()
    {
        if (_started) return;
        _started = true;
        _paths?.EnsureRoot();
        Info("app", "Saturn started");
    }

    public static IReadOnlyList<LogEntry> Snapshot()
    {
        lock (Buffer) return Buffer.ToArray();
    }

    public static void Clear()
    {
        lock (Buffer) Buffer.Clear();
    }

    public static void Trace(string source, string message) => Write(LogLevel.Trace, source, message);
    public static void Debug(string source, string message) => Write(LogLevel.Debug, source, message);
    public static void Info(string source, string message) => Write(LogLevel.Info, source, message);
    public static void Warn(string source, string message) => Write(LogLevel.Warn, source, message);
    public static void Error(string source, string message, Exception? ex = null) =>
        Write(LogLevel.Error, source, ex == null ? message : message + ": " + ex.Message);

    public static void Write(LogLevel level, string source, string message, string? raw = null)
    {
        if (level < MinimumLevel && level != LogLevel.Error) return;
        var entry = new LogEntry
        {
            Timestamp = DateTimeOffset.Now,
            Level = level,
            Source = source,
            Message = message,
            Raw = raw,
        };
        lock (Buffer)
        {
            Buffer.AddLast(entry);
            while (Buffer.Count > MaxMemoryEntries) Buffer.RemoveFirst();
        }
        Pending.Enqueue(entry);
        while (Pending.Count > MaxMemoryEntries) Pending.TryDequeue(out _);
        try { EntryAdded?.Invoke(entry); } catch { /* listeners must not break logging */ }
    }

    private static void FlushToFile()
    {
        if (Pending.IsEmpty || _paths == null) return;
        lock (FileLock)
        {
            try
            {
                _paths.EnsureRoot();
                var path = _paths.LogFile;
                RotateIfNeeded(path);
                var sb = new StringBuilder();
                while (Pending.TryDequeue(out var entry))
                    sb.AppendLine(entry.ToString());
                if (sb.Length > 0) File.AppendAllText(path, sb.ToString(), new UTF8Encoding(false));
            }
            catch
            {
                // Never let logging break the app.
            }
        }
    }

    private static void RotateIfNeeded(string path)
    {
        try
        {
            if (!File.Exists(path) || new FileInfo(path).Length < MaxFileBytes) return;
            for (var i = MaxFiles - 1; i >= 1; i--)
            {
                var from = path + "." + i;
                var to = path + "." + (i + 1);
                if (File.Exists(from)) File.Copy(from, to, overwrite: true);
            }
            File.Copy(path, path + ".1", overwrite: true);
            File.WriteAllText(path, "");
        }
        catch
        {
            // ignore rotation issues
        }
    }
}
