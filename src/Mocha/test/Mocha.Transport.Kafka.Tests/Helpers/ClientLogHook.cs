using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// Runs an action for every log message that contains a text, on the thread that logs it.
/// </summary>
internal sealed class ClientLogHook(string text, Action action) : ILoggerProvider, ILogger
{
    public void Register(IMessageBusHostBuilder builder)
        => builder.Services.AddLogging(b => b.SetMinimumLevel(LogLevel.Debug).AddProvider(this));

    public ILogger CreateLogger(string categoryName) => this;

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        if (formatter(state, exception).Contains(text, StringComparison.Ordinal))
        {
            action();
        }
    }

    public void Dispose()
    {
    }
}
