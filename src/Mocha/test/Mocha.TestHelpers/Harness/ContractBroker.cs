namespace Mocha.TestHelpers;

/// <summary>
/// The broker of one test, which the hosts that add its transport share.
/// </summary>
public sealed class ContractBroker(
    Action<IMessageBusHostBuilder> addTransport,
    Func<ValueTask> cleanup) : IAsyncDisposable
{
    public void AddTransport(IMessageBusHostBuilder builder) => addTransport(builder);

    public ValueTask DisposeAsync() => cleanup();
}
