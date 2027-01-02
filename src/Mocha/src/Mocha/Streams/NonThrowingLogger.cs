using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Mocha;

/// <summary>
/// A logger that drops what the inner logger fails to write, so that a broken log provider does not end
/// the thread or task that logs.
/// </summary>
internal sealed class NonThrowingLogger(ILogger inner) : ILogger
{
    public IDisposable? BeginScope<TState>(TState state) where TState : notnull
    {
        try
        {
            return inner.BeginScope(state);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public bool IsEnabled(LogLevel logLevel)
    {
        try
        {
            return inner.IsEnabled(logLevel);
        }
        catch (Exception)
        {
            return false;
        }
    }

    public void Log<TState>(
        LogLevel logLevel,
        EventId eventId,
        TState state,
        Exception? exception,
        Func<TState, Exception?, string> formatter)
    {
        try
        {
            inner.Log(logLevel, eventId, state, exception, formatter);
        }
        catch (Exception ex)
        {
            // The log is what failed, so only a debugger can be told.
            Debug.WriteLine(ex);
        }
    }
}
