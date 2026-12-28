using Microsoft.Extensions.Logging;

namespace Foam.AspNetCore.Tests;

internal sealed class StartupLog : ILoggerProvider, ILogger
{
    public List<string> CriticalMessages { get; } = [];

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => logLevel == LogLevel.Critical;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (IsEnabled(logLevel))
        {
            CriticalMessages.Add(formatter(state, exception));
        }
    }

    public void Dispose() { }
}
