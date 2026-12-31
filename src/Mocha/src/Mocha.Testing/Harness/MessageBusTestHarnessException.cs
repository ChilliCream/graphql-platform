namespace Mocha.Testing;

/// <summary>
/// The harness cannot do what a call asks for. The message says why.
/// </summary>
public sealed class MessageBusTestHarnessException : Exception
{
    internal MessageBusTestHarnessException(string message) : base(message)
    {
    }

    internal MessageBusTestHarnessException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}
