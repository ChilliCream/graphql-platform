using Microsoft.Extensions.DependencyInjection;
using Mocha.Testing;

namespace Mocha.Transport.InMemory.Tests;

public sealed class InMemoryHarnessContractTests : HarnessContractTests
{
    protected override Type TransportType => typeof(InMemoryMessagingTransport);

    protected override Task<HarnessHost> CreateHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        configure(builder);
        builder.AddInMemory(t => InMemoryTransportContractTests.Configure(t, topology));

        var host = new HarnessHost(builder.Services.BuildServiceProvider(), static () => default);
        return Task.FromResult(host);
    }
}
