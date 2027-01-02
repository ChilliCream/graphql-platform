namespace Mocha;

/// <summary>
/// Extension methods for configuring partition keys on message type descriptors.
/// </summary>
public static class PartitionKeyExtensions
{
    /// <summary>
    /// Sets the key that decides the partition of a message, which is sent as its UTF-8 bytes. A
    /// <c>null</c> key lets the broker choose any partition, and an empty string is a key.
    /// </summary>
    /// <typeparam name="TMessage">The message type.</typeparam>
    /// <param name="descriptor">The message type descriptor.</param>
    /// <param name="extractor">A function that returns the partition key of a message.</param>
    /// <returns>The descriptor for method chaining.</returns>
    public static IMessageTypeDescriptor UsePartitionKey<TMessage>(
        this IMessageTypeDescriptor descriptor,
        Func<TMessage, string?> extractor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(extractor);

        descriptor.Extend().Configuration.Features.Set(PartitionKeyExtractor.Create(extractor));

        return descriptor;
    }
}
