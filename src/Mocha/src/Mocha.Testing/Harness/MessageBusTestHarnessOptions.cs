namespace Mocha.Testing;

/// <summary>
/// Configures the test harness of one host.
/// </summary>
public sealed class MessageBusTestHarnessOptions
{
    internal MessageBusTestHarnessOptions()
    {
    }

    internal bool UnreadFailuresAllowed { get; private set; }

    /// <summary>
    /// Allows the test to leave failures and skipped messages of the host unread.
    /// </summary>
    /// <returns>The same options.</returns>
    public MessageBusTestHarnessOptions AllowUnreadFailures()
    {
        UnreadFailuresAllowed = true;
        return this;
    }
}
