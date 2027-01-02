namespace Mocha.Transport.Kafka;

/// <summary>
/// Configures how a group consumes a topic.
/// </summary>
public interface IKafkaStreamDescriptor
{
    /// <summary>
    /// Consumes the topic with a handler. A handler runs on the streams that name it, and on no other
    /// endpoint of this transport. A batch handler gets consecutive records of one partition.
    /// </summary>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaStreamDescriptor Handler<THandler>() where THandler : class, IHandler;

    /// <summary>
    /// Consumes the topic with a consumer.
    /// </summary>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaStreamDescriptor Consumer<TConsumer>() where TConsumer : class, IConsumer;

    /// <summary>
    /// Sets the message type of a record that names none, which is a record without the headers
    /// <c>x-message-type</c> and <c>x-enclosed-message-types</c>. Without it such a record is passed over.
    /// </summary>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaStreamDescriptor DefaultMessageType<TMessage>() where TMessage : notnull;

    /// <summary>
    /// Sets where the group starts to read a partition that it has no position for. It must be set.
    /// </summary>
    /// <param name="position">The position to start at.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaStreamDescriptor StartFrom(StreamPosition position);

    /// <summary>
    /// Sets the number of partitions that are handled at the same time in this process, each with
    /// one record or one batch. The default is twice the number of processors.
    /// </summary>
    /// <param name="maxConcurrency">A number greater than zero.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaStreamDescriptor MaxConcurrency(int maxConcurrency);

    /// <summary>
    /// Configures what happens when a record still fails after its retries. The default is to
    /// block. The records of a failed batch of several are first handled again one at a time.
    /// </summary>
    /// <param name="configure">A delegate that chooses the action.</param>
    /// <returns>The descriptor for method chaining.</returns>
    IKafkaStreamDescriptor OnFailure(Action<IStreamFailureDescriptor> configure);
}
