using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;

namespace DWIS.RealTime.OpcFoundation.Tests;

/// <summary>A logger factory that keeps every message, for the tests that read the log (T-SEC-5, D-60).</summary>
public sealed class LogCapture : ILoggerFactory
{
    /// <summary>The messages in order, as "{Level} {Category}: {Message}".</summary>
    public ConcurrentQueue<string> Lines { get; } = new();

    public ILogger CreateLogger(string categoryName) => new Logger(categoryName, Lines);

    public void AddProvider(ILoggerProvider provider)
    {
    }

    public void Dispose()
    {
    }

    private sealed class Logger(string category, ConcurrentQueue<string> lines) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Enqueue($"{logLevel} {category}: {formatter(state, exception)}");
    }
}
