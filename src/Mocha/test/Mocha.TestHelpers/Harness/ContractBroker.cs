namespace Mocha.TestHelpers;

/// <summary>
/// The broker of one test, which the hosts that add its transport share.
/// </summary>
public sealed class ContractBroker(
    Action<IMessageBusHostBuilder> addTransport,
    Action<IMessageBusHostBuilder, string> addTransportConsuming,
    Func<ValueTask> cleanup) : IAsyncDisposable
{
    public void AddTransport(IMessageBusHostBuilder builder) => addTransport(builder);

    /// <summary>
    /// Adds the transport with an error endpoint on the queue, whose messages
    /// <see cref="SharedBrokerHarnessContractTests.MovedOrderConsumer"/> consumes.
    /// </summary>
    public void AddTransportConsuming(IMessageBusHostBuilder builder, string queueName)
        => addTransportConsuming(builder, queueName);

    public ValueTask DisposeAsync() => cleanup();
}
