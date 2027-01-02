namespace Mocha.Inbox;

/// <summary>
/// Provides extension methods to register inbox infrastructure on <see cref="IMessageBusHostBuilder"/>.
/// </summary>
public static class InboxCoreServiceCollectionExtensions
{
    /// <summary>
    /// Registers the core inbox services and inserts the inbox consumer middleware into the message bus pipeline.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The middleware is appended to the <b>consumer</b> pipeline once, however often this method is
    /// called. A claim takes part in a transaction only when the middleware that begins it runs
    /// before the inbox.
    /// </para>
    /// </remarks>
    /// <param name="builder">The message bus host builder to configure.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IMessageBusHostBuilder UseInboxCore(this IMessageBusHostBuilder builder)
    {
        builder.ConfigureMessageBus(static x =>
            ((MessageBusBuilder)x).TryUseConsume(InboxConsumerMiddlewares.Inbox));

        return builder;
    }
}
