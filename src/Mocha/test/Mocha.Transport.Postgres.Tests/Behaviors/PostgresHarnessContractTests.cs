using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Testing;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class PostgresHarnessContractTests(PostgresFixture fixture) : HarnessContractTests
{
    private DatabaseContext? _database;

    protected override Type TransportType => typeof(PostgresMessagingTransport);

    protected override async Task<HarnessHost> CreateHostAsync(
        ContractTopology topology,
        Action<IMessageBusHostBuilder> configure)
    {
        var db = await fixture.CreateDatabaseAsync($"harness_{Guid.NewGuid():N}");
        _database = db;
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
    public async Task Verify_Should_PrintBothBlocks_When_TheTransportMovesAMessageWithoutAType()
    {
        // arrange
        var recorder = new DeliveryRecorder();
        var host = await StartHostAsync(
            ContractTopology.ConsumedErrorQueue,
            builder =>
            {
                builder.AddDiagnosticEventListener(recorder);
                builder.AddEventHandler<TransportContractTests.FailingOrderHandler>();
                builder.AddConsumer<TransportContractTests.OrderErrorConsumer>();
            });
        await using var hostDisposal = host;

        // act
        await PostgresTransportContractTests.InsertExhaustedMessageAsync(_database!, "m1");
        await recorder.WaitAsync(
            MessageDeliveryKind.Acknowledged,
            $"/q/{TransportContractTests.OrdersErrorQueue}",
            1,
            TestToken);
        await host.Harness.WaitUntilIdleAsync(TestToken);

        // assert
        var unread = Assert.Throws<MessageBusTestHarnessException>(host.Harness.Verify);
        var skipped = Assert.Single(host.Harness.Skipped());
        Assert.Same(skipped.Envelope, skipped.Message);
        Assert.Equal(
            "A message was moved to an error queue or dropped, although no failed handler "
            + "attempt was recorded.\n\n"
            + "  unknown message  sent outside a handler\n\n"
            + "No handler matched a message and the test never read harness.Skipped<T>().\n\n"
            + "  unknown message  sent outside a handler\n"
            + "  └─ skipped, no handler matched",
            unread.Message);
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
