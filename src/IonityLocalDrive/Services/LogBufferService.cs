using System.Collections.Concurrent;

namespace IonityLocalDrive.Services;

/// <summary>
/// Captures the host startup report and all application log lines in a ring
/// buffer so the PWA can show them in its Logs panel — phones see exactly what
/// the host console sees, including the live pairing code.
/// </summary>
public sealed class LogBufferService : ILoggerProvider
{
    private const int Capacity = 400;
    private readonly ConcurrentQueue<Entry> _entries = new();
    private long _nextId;

    /// <summary>Startup report lines (addresses, storage, ports…).</summary>
    public IReadOnlyList<string> Report { get; private set; } = [];

    public void SetReport(IEnumerable<string> lines) => Report = lines.ToList();

    public void Add(LogLevel level, string category, string message)
    {
        _entries.Enqueue(new Entry(
            Interlocked.Increment(ref _nextId),
            DateTimeOffset.Now,
            level.ToString(),
            category,
            message));
        while (_entries.Count > Capacity && _entries.TryDequeue(out _)) { }
    }

    public (long LastId, List<object> Items) Snapshot(long afterId) =>
        (Interlocked.Read(ref _nextId),
         _entries.Where(e => e.Id > afterId)
                 .Select(object (e) => new { id = e.Id, t = e.Time, lvl = e.Level, cat = ShortCategory(e.Category), msg = e.Message })
                 .ToList());

    /// <summary>Typed tail for the console dashboard.</summary>
    public (long LastId, List<(DateTimeOffset Time, string Level, string Category, string Message)> Items) TypedSnapshot(long afterId) =>
        (Interlocked.Read(ref _nextId),
         _entries.Where(e => e.Id > afterId)
                 .Select(e => (e.Time, e.Level, ShortCategory(e.Category), e.Message))
                 .ToList());

    private static string ShortCategory(string category)
    {
        var dot = category.LastIndexOf('.');
        return dot >= 0 ? category[(dot + 1)..] : category;
    }

    public ILogger CreateLogger(string categoryName) => new BufferLogger(this, categoryName);
    public void Dispose() { }

    private sealed record Entry(long Id, DateTimeOffset Time, string Level, string Category, string Message);

    private sealed class BufferLogger(LogBufferService buffer, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) =>
            logLevel >= LogLevel.Warning ||
            (logLevel == LogLevel.Information && !category.StartsWith("Microsoft.AspNetCore", StringComparison.Ordinal));
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel)) return;
            var message = formatter(state, exception);
            if (exception is not null) message += " — " + exception.Message;
            buffer.Add(logLevel, category, message);
        }
    }
}
