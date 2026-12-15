using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;


namespace SqlServerAnalysisServices.Test;

/// <summary>
/// Captures what the library logged, so a test can assert on decisions that leave no other trace -
/// whether TABLOCK was taken, which order hint was chosen, how many partitions were used.
/// </summary>
public sealed class TestLogger : ILogger, ILoggerFactory
{
    private readonly ConcurrentQueue<string> _messages = new();

    /// <summary>A shared instance for fixtures that do not assert on output.</summary>
    public static TestLogger Instance { get; } = new();

    /// <summary>Everything logged so far, oldest first.</summary>
    public IReadOnlyList<string> Messages => [.. _messages];

    /// <summary>True when some logged line contains <paramref name="fragment"/>.</summary>
    public bool Logged(string fragment) =>
        _messages.Any(m => m.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    /// <summary>Forgets everything logged so far.</summary>
    public void Clear() => _messages.Clear();

    /// <inheritdoc />
    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        _messages.Enqueue($"[{logLevel}] {formatter(state, exception)}");
        if (exception is not null)
            _messages.Enqueue($"[{logLevel}] {exception}");
    }

    /// <inheritdoc />
    public bool IsEnabled(LogLevel logLevel) => true;

    /// <inheritdoc />
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName) => this;

    /// <inheritdoc />
    public void AddProvider(ILoggerProvider provider) { }

    /// <inheritdoc />
    public void Dispose() { }

    /// <summary>Typed view of this logger, for constructors that want <see cref="ILogger{T}"/>.</summary>
    public ILogger<T> For<T>() => new Typed<T>(this);

    private sealed class Typed<T>(TestLogger inner) : ILogger<T>
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            inner.Log(logLevel, eventId, state, exception, formatter);
    }
}

/// <summary>A logger factory that discards everything, for tests that do not inspect output.</summary>
public static class SilentLogger
{
    /// <summary>The shared no-op factory.</summary>
    public static ILoggerFactory Factory { get; } = NullLoggerFactory.Instance;
}
