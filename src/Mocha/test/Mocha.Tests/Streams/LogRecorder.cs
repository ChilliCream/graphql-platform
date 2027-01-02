using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mocha.Tests.Streams;

/// <summary>
/// A log provider that keeps the errors and warnings, and can be told to fail.
/// </summary>
internal sealed class LogRecorder : ILoggerProvider, ILogger
{
    private readonly ConcurrentQueue<string> _errors = new();
    private readonly ConcurrentQueue<string> _warnings = new();
    private readonly ConcurrentQueue<Exception?> _exceptions = new();

    public IReadOnlyList<string> Errors => [.. _errors];

    public IReadOnlyList<string> Warnings => [.. _warnings];

    /// <summary>
    /// The exceptions of the errors, in the same order.
    /// </summary>
    public IReadOnlyList<Exception?> Exceptions => [.. _exceptions];

    /// <summary>
    /// Whether every write fails.
    /// </summary>
    public bool Throws { get; set; }

    /// <summary>
    /// Whether every question for an enabled level fails.
    /// </summary>
    public bool ThrowsOnLevelCheck { get; set; }

    /// <summary>
    /// Runs for every warning, on the thread that logs it.
    /// </summary>
    public Action? OnWarning { get; set; }

    public void Register(IServiceCollection services) => services.AddLogging(b => b.AddProvider(this));

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel)
    {
        ThrowWhen(ThrowsOnLevelCheck);

        return true;
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        ThrowWhen(Throws);

        if (logLevel >= LogLevel.Error)
        {
            _errors.Enqueue(formatter(state, exception));
            _exceptions.Enqueue(exception);
        }
        else if (logLevel == LogLevel.Warning)
        {
            _warnings.Enqueue(formatter(state, exception));
            OnWarning?.Invoke();
        }
    }

    public void Dispose()
    {
    }

    private static void ThrowWhen(bool broken)
    {
        if (broken)
        {
            throw new InvalidOperationException("The log provider is broken.");
        }
    }
}
