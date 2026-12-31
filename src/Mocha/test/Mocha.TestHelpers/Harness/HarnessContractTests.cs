using Xunit;

namespace Mocha.TestHelpers;

/// <summary>
/// The tests of the harness. Every transport runs them through a derived class that builds the
/// host.
/// </summary>
public abstract partial class HarnessContractTests
{
    protected static CancellationToken TestToken => TestContext.Current.CancellationToken;

    /// <summary>
    /// The type of the transport that <see cref="CreateHostAsync"/> registers.
    /// </summary>
    protected abstract Type TransportType { get; }

    protected abstract Task<HarnessHost> CreateHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure);

    protected async Task<HarnessHost> StartHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var host = await CreateHostAsync(topology, configure).ConfigureAwait(false);

        try
        {
            await host.Harness.StartAsync(TestToken).ConfigureAwait(false);
            return host;
        }
        catch
        {
            await host.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }
}
