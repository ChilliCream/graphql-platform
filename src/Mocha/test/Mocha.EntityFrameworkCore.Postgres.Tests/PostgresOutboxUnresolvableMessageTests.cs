using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxUnresolvableMessageTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private const int PastFormerLimit = 10;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Outbox_Should_DeliverMessage_When_MessageTypeIsNotRegistered()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        var recorder = new DeliveryRecorder();
        await using var host = await StartHostAsync(connectionString, recorder);

        var runtime = host.Services.GetRequiredService<IMessagingRuntime>();
        var knownType = runtime.GetMessageType(typeof(KnownEvent));

        // The row mimics a message written before a restart, whose type this host has not registered yet.
        await MessageRows.InsertOutboxAsync(
            connectionString,
            new MessageEnvelope
            {
                MessageId = Guid.NewGuid().ToString(),
                MessageType = "urn:message:Mocha.Tests:UnregisteredEvent",
                EnclosedMessageTypes = [knownType.Identity],
                ContentType = MessageContentType.Json.Value,
                DestinationAddress = runtime.GetPublishEndpoint(knownType).Address!.ToString(),
                Body = JsonSerializer.SerializeToUtf8Bytes(new KnownEvent())
            },
            TestContext.Current.CancellationToken);

        // act
        host.Services.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext)).Set();

        // assert
        await recorder.Delivered.Task.WaitAsync(s_timeout, TestContext.Current.CancellationToken);
        var remaining = await MessageRows.WaitForOutboxCountAsync(
            connectionString,
            0,
            s_timeout,
            TestContext.Current.CancellationToken);
        Assert.Equal(0, remaining);
    }

    [Fact]
    public async Task Outbox_Should_RetryMessage_When_DestinationIsUnresolvable()
    {
        // arrange
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartHostAsync(connectionString, new DeliveryRecorder());

        var runtime = host.Services.GetRequiredService<IMessagingRuntime>();
        var knownType = runtime.GetMessageType(typeof(KnownEvent));

        var id = await MessageRows.InsertOutboxAsync(
            connectionString,
            new MessageEnvelope
            {
                MessageId = Guid.NewGuid().ToString(),
                MessageType = knownType.Identity,
                DestinationAddress = "nowhere://unknown"
            },
            timesSent: PastFormerLimit,
            TestContext.Current.CancellationToken);

        // act
        host.Services.GetRequiredKeyedService<IOutboxSignal>(typeof(TestDbContext)).Set();

        // assert
        var timesSent = await MessageRows.WaitForOutboxTimesSentAsync(
            connectionString,
            id,
            PastFormerLimit + 1,
            s_timeout,
            TestContext.Current.CancellationToken);
        Assert.Equal(PastFormerLimit + 1, timesSent);
    }

    private static async Task<MessagingTestHost> StartHostAsync(string connectionString, DeliveryRecorder recorder)
    {
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        services.AddDbContext<TestDbContext>(o => o.UseTestNpgsql(connectionString));

        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresOutbox());
        builder.AddEventHandler<KnownEventHandler>();
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        }

        return await MessagingTestHost.StartAsync(provider, TestContext.Current.CancellationToken);
    }

    public sealed class KnownEvent;

    public sealed class KnownEventHandler(DeliveryRecorder recorder) : IEventHandler<KnownEvent>
    {
        public ValueTask HandleAsync(KnownEvent message, CancellationToken cancellationToken)
        {
            recorder.Delivered.TrySetResult();
            return default;
        }
    }

    public sealed class DeliveryRecorder
    {
        public TaskCompletionSource Delivered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
