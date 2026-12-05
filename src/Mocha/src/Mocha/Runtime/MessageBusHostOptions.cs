namespace Mocha;

/// <summary>
/// Host-level options that control how the message bus runtime is started.
/// </summary>
public sealed class MessageBusHostOptions
{
    /// <summary>
    /// Gets or sets the mode the runtime is started with. The default is
    /// <see cref="MessagingRuntimeMode.SendAndReceive"/>. With <see cref="MessagingRuntimeMode.SendOnly"/>,
    /// reply receive endpoints are consumed and all other receive endpoints are not.
    /// </summary>
    public MessagingRuntimeMode RuntimeMode { get; set; }

    internal bool IsRuntimeStarted { get; set; }
}
