using System.Net;
using CookieCrumble.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore;
using Mocha.Outbox;
using Mocha.Scheduling;
using Mocha.Transport.RabbitMQ.Tests.Helpers;
using RabbitMQ.Client;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Transport.RabbitMQ.Tests.Behaviors;

/// <summary>
/// RabbitMQ with the Postgres scheduling store, which stores scheduled messages and delayed
/// redeliveries.
/// </summary>
[Collection(RabbitMQCollections.Messaging)]
public sealed class StoredSchedulingTests(RabbitMQFixture fixture, PostgreSqlResource postgres)
    : IClassFixture<PostgreSqlResource>
{
    // The queues deliver one message at a time, so that a handler that ran for a message has
    // also run for every message that entered its queue before it.
    private const string FailingQueue = "failing";
    private const string OtherQueue = "other";

    private const string Failing = nameof(TransportContractTests.FlakyOrderHandler);
    private const string Other = nameof(TransportContractTests.FirstOrderHandler);

    private static readonly TimeSpan s_delay = TimeSpan.FromHours(1);

    private static readonly DateTimeOffset s_start = new(2030, 1, 1, 12, 0, 0, TimeSpan.Zero);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_RedeliverToTheFailedQueueOnly_When_RedeliveryIsStored(
        bool useOutbox)
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var clock = new FakeTimeProvider(s_start);
        await using var host = await StartHostAsync(
            vhost,
            await CreateDatabaseAsync(),
            clock,
            failures: 1,
            useOutbox);

        // act
        await host.PublishAsync("first");
        await host.Events.WaitAsync(Redelivered, 1, TestToken);
        clock.Advance(DueTimeOfRedelivery(host) - clock.GetUtcNow());
        await host.Events.WaitAsync(ScheduleRelayed, 1, TestToken);
        await host.PublishAsync("second");
        await host.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(1)),
            TestToken);

        // assert
        var facts = host.Events.Facts;
        var ids = MessageIds(facts);
        Assert.Equal([ids[0], ids[0], ids[1]], HandledBy(facts, Failing));
        Assert.Equal([ids[0], ids[1]], HandledBy(facts, Other));
        // Only the two publishes of the test went through the outbox.
        Assert.Equal(useOutbox ? 2 : 0, facts.Count(f => f.Kind == OutboxStaged));
    }

    [Fact]
    public async Task Redelivery_Should_ReachTheFailedQueueOnly_When_ALaterHostSendsIt()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var database = await CreateDatabaseAsync();
        string? redelivered;
        DateTimeOffset dueTime;

        await using (var first = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(s_start),
            failures: 1))
        {
            await first.PublishAsync("first");
            // Both copies of the publish are settled.
            await first.Events.WaitAsync(Redelivered, 1, TestToken);
            await first.Events.WaitAsync(Acknowledged, 2, TestToken);
            redelivered = MessageIds(first.Events.Facts).Single();
            dueTime = DueTimeOfRedelivery(first);
        }

        // act
        await using var later = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(dueTime),
            failures: 0);
        await later.Events.WaitAsync(ScheduleRelayed, 1, TestToken);
        await later.PublishAsync("second");
        await later.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(1)),
            TestToken);

        // assert
        var facts = later.Events.Facts;
        var second = MessageIds(facts)[1];
        Assert.Equal([redelivered, second], HandledBy(facts, Failing));
        Assert.Equal([second], HandledBy(facts, Other));
    }

    [Fact]
    public async Task ReplyAsync_Should_RedeliverToTheFailedQueueOnly_When_ReplyWasSentToAnExchange()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var clock = new FakeTimeProvider(s_start);
        await using var host = await StartHostAsync(
            vhost,
            await CreateDatabaseAsync(),
            clock,
            failures: 1);
        var runtime = host.Services.GetRequiredService<IMessagingRuntime>();
        var publish = (RabbitMQDispatchEndpoint)runtime.GetPublishEndpoint(
            runtime.GetMessageType(typeof(OrderCreated)));
        var exchange = new Uri($"rabbitmq:///e/{publish.Exchange!.Name}");

        // act
        await using (var scope = host.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<IMessageBus>().ReplyAsync(
                new OrderCreated { OrderId = "first" },
                new ReplyOptions { ReplyAddress = exchange },
                TestToken);
        }

        await host.Events.WaitAsync(Redelivered, 1, TestToken);
        clock.Advance(DueTimeOfRedelivery(host) - clock.GetUtcNow());
        await host.Events.WaitAsync(ScheduleRelayed, 1, TestToken);
        await host.PublishAsync("second");
        await host.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(1)),
            TestToken);

        // assert
        var facts = host.Events.Facts;
        var ids = MessageIds(facts);
        Assert.Equal([ids[0], ids[0], ids[1]], HandledBy(facts, Failing));
        Assert.Equal([ids[0], ids[1]], HandledBy(facts, Other));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReachEverySubscriber_When_MessageIsStored()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var clock = new FakeTimeProvider(s_start);
        await using var host = await StartHostAsync(
            vhost,
            await CreateDatabaseAsync(),
            clock,
            failures: 0);

        // act
        await host.PublishAsync("first", new PublishOptions { ScheduledTime = s_start + s_delay });
        clock.Advance(s_delay);
        await host.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(0)),
            TestToken);

        // assert
        var facts = host.Events.Facts;
        var id = Assert.Single(MessageIds(facts));
        Assert.Equal([id], HandledBy(facts, Failing));
        Assert.Equal([id], HandledBy(facts, Other));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReachEverySubscriber_When_RowHasNoEndpointAddress()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var database = await CreateDatabaseAsync();
        var clock = new FakeTimeProvider(s_start);
        await using var host = await StartHostAsync(vhost, database, clock, failures: 0);
        await host.PublishAsync("first", new PublishOptions { ScheduledTime = s_start + s_delay });

        // A row that a version without the column wrote.
        await using (var context = CreateContext(database))
        {
            await context.Database.ExecuteSqlRawAsync(
                """UPDATE "scheduled_messages" SET "endpoint_address" = NULL;""",
                TestToken);
        }

        // act
        clock.Advance(s_delay);
        await host.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(0)),
            TestToken);

        // assert
        var facts = host.Events.Facts;
        var id = Assert.Single(MessageIds(facts));
        Assert.Equal([id], HandledBy(facts, Failing));
        Assert.Equal([id], HandledBy(facts, Other));
    }

    [Fact]
    public async Task ScheduleSendAsync_Should_ReachItsQueue_When_MessageIsStored()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var clock = new FakeTimeProvider(s_start);
        await using var host = await StartHostAsync(
            vhost,
            await CreateDatabaseAsync(),
            clock,
            failures: 0,
            configure: b => b.AddRequestHandler<TransportContractTests.PaymentHandler>());
        await using var scope = host.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.ScheduleSendAsync(
            new ProcessPayment { OrderId = "first", Amount = 1 },
            s_start + s_delay,
            TestToken);
        clock.Advance(s_delay);
        await host.Events.WaitAsync(HandlerSucceeded, 1, TestToken);

        // assert
        Assert.Equal(
            nameof(TransportContractTests.PaymentHandler),
            Assert.Single(host.Events.Of(HandlerStarted)).Consumer);
    }

    [Fact]
    public async Task RequestAsync_Should_ReceiveTheReply_When_ALaterHostSendsIt()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var database = await CreateDatabaseAsync();
        // Short enough that the request does not time out.
        var dueTime = s_start + TimeSpan.FromSeconds(1);

        void Reply(IMessageBusHostBuilder builder)
        {
            builder.AddRequestHandler<GetOrderStatusHandler>();
            ScheduleReplies(builder, dueTime);
        }

        await using var requester = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(s_start),
            failures: 0);
        await using var scope = requester.Services.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        Task<OrderStatusResponse> request;

        await using (var replier = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(s_start),
            failures: 0,
            configure: Reply))
        {
            request = bus
                .RequestAsync(new GetOrderStatus { OrderId = "first" }, TestToken)
                .AsTask();
            // The request is settled, so that the later host does not receive it again.
            await replier.Events.WaitAsync(Acknowledged, 1, TestToken);
        }

        // act
        await using var later = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(dueTime),
            failures: 0,
            configure: Reply);
        var response = await request.WaitAsync(TestTimeouts.Signal, TestToken);

        // assert
        Assert.Equal("Shipped", response.Status);
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReachEverySubscriber_When_HostNameOfBrokerDiffers()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var database = await CreateDatabaseAsync();

        await using (var first = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(s_start),
            failures: 0))
        {
            await first.PublishAsync(
                "first",
                new PublishOptions { ScheduledTime = s_start + s_delay });
        }

        await using var proxy = new TcpProxy(
            vhost.ConnectionSettings.HostName,
            vhost.ConnectionSettings.Port);
        var clock = new FakeTimeProvider(s_start);
        await using var later = await StartHostAsync(
            vhost,
            database,
            clock,
            failures: 0,
            connectionFactory: ConnectThrough(proxy, vhost));

        // act
        clock.Advance(s_delay);
        await later.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(0)),
            TestToken);

        // assert
        var facts = later.Events.Facts;
        var id = Assert.Single(MessageIds(facts));
        Assert.Equal([id], HandledBy(facts, Failing));
        Assert.Equal([id], HandledBy(facts, Other));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReachEverySubscriber_When_VirtualHostChanged()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        await using var renamed = await fixture.CreateVhostAsync("renamed");
        var database = await CreateDatabaseAsync();

        await using (var first = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(s_start),
            failures: 0))
        {
            await first.PublishAsync(
                "first",
                new PublishOptions { ScheduledTime = s_start + s_delay });
        }

        var clock = new FakeTimeProvider(s_start);
        await using var later = await StartHostAsync(renamed, database, clock, failures: 0);

        // act
        clock.Advance(s_delay);
        await later.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(0)),
            TestToken);

        // assert
        var facts = later.Events.Facts;
        var id = Assert.Single(MessageIds(facts));
        Assert.Equal([id], HandledBy(facts, Failing));
        Assert.Equal([id], HandledBy(facts, Other));
    }

    [Fact]
    public async Task Redelivery_Should_NotBeSent_When_HostNameOfBrokerDiffers()
    {
        // arrange
        await using var vhost = await fixture.CreateVhostAsync();
        var database = await CreateDatabaseAsync();
        DateTimeOffset dueTime;

        await using (var first = await StartHostAsync(
            vhost,
            database,
            new FakeTimeProvider(s_start),
            failures: 1))
        {
            await first.PublishAsync("first");
            // Both copies of the publish are settled.
            await first.Events.WaitAsync(Redelivered, 1, TestToken);
            await first.Events.WaitAsync(Acknowledged, 2, TestToken);
            dueTime = DueTimeOfRedelivery(first);
        }

        await using var proxy = new TcpProxy(
            vhost.ConnectionSettings.HostName,
            vhost.ConnectionSettings.Port);
        var clock = new FakeTimeProvider(s_start);
        await using var later = await StartHostAsync(
            vhost,
            database,
            clock,
            failures: 0,
            connectionFactory: ConnectThrough(proxy, vhost));

        // act
        clock.Advance(dueTime - s_start);
        await later.Events.WaitAsync(ScheduleRelayFailed, 1, TestToken);
        await later.PublishAsync("second");
        await later.Events.WaitAsync(
            facts => BothHandled(facts, MessageIds(facts).ElementAtOrDefault(0)),
            TestToken);

        // assert
        var facts = later.Events.Facts;
        var second = Assert.Single(MessageIds(facts));
        Assert.Equal([second], HandledBy(facts, Failing));
        Assert.Equal([second], HandledBy(facts, Other));
    }

    // The policy adds jitter to the delay, so the event tells when the redelivery is due.
    private static DateTimeOffset DueTimeOfRedelivery(Host host)
        => host.Events.Of(Redelivered).Single().DueTime!.Value;

    private static bool BothHandled(IReadOnlyList<DeliveryFact> facts, string? messageId)
        => messageId is not null
            && HandledBy(facts, Failing).Contains(messageId)
            && HandledBy(facts, Other).Contains(messageId);

    private static List<string?> HandledBy(IReadOnlyList<DeliveryFact> facts, string consumer)
        => facts
            .Where(f => f.Kind == HandlerStarted && f.Consumer == consumer)
            .Select(f => f.MessageId)
            .ToList();

    // The IDs of the messages whose handlers started, in the order of their first start.
    private static List<string?> MessageIds(IReadOnlyList<DeliveryFact> facts)
        => facts
            .Where(f => f.Kind == HandlerStarted)
            .Select(f => f.MessageId)
            .Distinct()
            .ToList();

    private static void ScheduleReplies(
        IMessageBusHostBuilder builder,
        DateTimeOffset scheduledTime)
        => builder.ConfigureMessageBus(bus =>
            bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        if (context.Headers.IsReplyOrFault())
                        {
                            context.ScheduledTime = scheduledTime;
                        }

                        return next(context);
                    },
                    "ScheduleReplies"),
                before: "Scheduling"));

    // Names the broker by another host and port than the fixture does.
    private static ConnectionFactory ConnectThrough(TcpProxy proxy, VhostContext vhost)
        => new()
        {
            Uri = vhost.ConnectionSettings.Uri,
            VirtualHost = vhost.VhostName,
            HostName = IPAddress.Loopback.ToString(),
            Port = proxy.Port
        };

    private static ScheduleDbContext CreateContext(string connectionString)
        => new(
            new DbContextOptionsBuilder<ScheduleDbContext>()
                .UseNpgsql(connectionString)
                .Options);

    private async Task<string> CreateDatabaseAsync()
    {
        var database = $"scheduling_{Guid.NewGuid():N}";
        await postgres.CreateDatabaseAsync(database);
        var connectionString = postgres.GetConnectionString(database);
        await using var context = CreateContext(connectionString);
        await context.Database.EnsureCreatedAsync(TestToken);

        return connectionString;
    }

    // The failing handler fails the given number of times and is then redelivered after s_delay.
    private static async Task<Host> StartHostAsync(
        VhostContext vhost,
        string connectionString,
        TimeProvider clock,
        int failures,
        bool useOutbox = false,
        Action<IMessageBusHostBuilder>? configure = null,
        IConnectionFactory? connectionFactory = null)
    {
        var events = new DeliveryRecorder();
        var services = new ServiceCollection();
        services.AddSingleton(connectionFactory ?? vhost.ConnectionFactory);
        services.AddSingleton(clock);
        services.AddSingleton(new TransportContractTests.FailureBudget(failures));
        services.AddDbContext<ScheduleDbContext>(o => o.UseNpgsql(connectionString));

        var builder = services
            .AddMessageBus()
            .AddDiagnosticEventListener(events)
            .AddResilience(p => p.On<InvalidOperationException>().Redeliver([s_delay]))
            .AddEventHandler<TransportContractTests.FlakyOrderHandler>()
            .AddEventHandler<TransportContractTests.FirstOrderHandler>()
            .AddEntityFramework<ScheduleDbContext>(ef =>
            {
                ef.UsePostgresScheduling();

                if (useOutbox)
                {
                    ef.UsePostgresOutbox(o => o.RequireTransaction = false);
                }
            });
        configure?.Invoke(builder);
        builder.AddRabbitMQ(t =>
        {
            t.Endpoint(FailingQueue)
                .Handler<TransportContractTests.FlakyOrderHandler>()
                .MaxConcurrency(1);
            t.Endpoint(OtherQueue)
                .Handler<TransportContractTests.FirstOrderHandler>()
                .MaxConcurrency(1);
        });

        var host = new Host(services.BuildServiceProvider(), events);
        await host.StartAsync();

        return host;
    }

    public sealed class ScheduleDbContext(DbContextOptions<ScheduleDbContext> options)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            modelBuilder.AddPostgresScheduledMessages();
        }
    }

    private sealed class Host(ServiceProvider provider, DeliveryRecorder events) : IAsyncDisposable
    {
        private readonly List<IHostedService> _services = [];

        public IServiceProvider Services => provider;

        public DeliveryRecorder Events => events;

        public async Task StartAsync()
        {
            foreach (var service in provider.GetServices<IHostedService>())
            {
                await service.StartAsync(TestToken);
                _services.Add(service);
            }
        }

        public async Task PublishAsync(string orderId, PublishOptions options = default)
        {
            await using var scope = provider.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<IMessageBus>()
                .PublishAsync(new OrderCreated { OrderId = orderId }, options, TestToken);
        }

        public async ValueTask DisposeAsync()
        {
            // A host stops with a shutdown timeout, after which handlers that still run are
            // cancelled.
            using var shutdownTimeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));

            for (var i = _services.Count - 1; i >= 0; i--)
            {
                await _services[i].StopAsync(shutdownTimeout.Token);
            }

            _services.Clear();
            await provider.DisposeAsync();
        }
    }
}
