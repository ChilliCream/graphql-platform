using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Testing;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresHarnessContractTests(PostgresFixture fixture) : HarnessContractTests
{
    protected override Type TransportType => typeof(PostgresMessagingTransport);

    protected override async Task<HarnessHost> CreateHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        var builder = new ServiceCollection().AddMessageBusTestHarness().AddMessageBus();
        configure(builder);
        builder.AddPostgres(
            t =>
            {
                t.ConnectionString(db.ConnectionString);
                PostgresTransportContractTests.Configure(t, topology);
            });

        return new HarnessHost(builder.Services.BuildServiceProvider(), db.DisposeAsync);
    }

    [Fact]
    public async Task ScheduleSendAsync_Should_LeaveTheHostIdle_When_TheTargetIsAnUnreadErrorQueue()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var clock = new FakeTimeProvider(DateTimeOffset.UtcNow);
        var host = await StartHostAsync(
            ContractTopology.UnconsumedErrorQueue,
            builder =>
            {
                builder.Services.AddSingleton<TimeProvider>(clock);
                builder.AddDiagnosticEventListener(recorder);
                builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
            });
        await using var hostDisposal = host;
        var transport = host.Services.GetRequiredService<IMessagingRuntime>().Transports.Single();
        var errorQueue = new Uri(
            transport.Topology.Address,
            $"q/{TransportContractTests.OrdersErrorQueue}");

        // act
        await host.RunAsync(
            async bus => await bus.ScheduleSendAsync(
                new ProcessPayment { OrderId = "o1", Amount = 1 },
                clock.GetUtcNow().AddHours(1),
                new SendOptions { Endpoint = errorQueue },
                TestToken));
        await host.Harness.WaitUntilIdleAsync(TestToken);
        clock.Advance(TimeSpan.FromHours(2));
        var wait = host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.True(wait.IsCompletedSuccessfully);
        var scheduled = Assert.Single(recorder.Of(MessageDeliveryKind.Scheduled));
        var enqueued = Assert.Single(recorder.Of(MessageDeliveryKind.Enqueued));
        Assert.Equal(
            ($"/q/{TransportContractTests.OrdersErrorQueue}", scheduled.Token),
            (enqueued.Queue, enqueued.Token));
        await wait;
    }
}
