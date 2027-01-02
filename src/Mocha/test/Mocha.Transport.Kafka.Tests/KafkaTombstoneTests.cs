using System.Collections.Concurrent;
using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaTombstoneTests(KafkaFixture kafka, PostgresFixture postgres)
    : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_ProduceTheSameRecord_When_DirectOutboxAndScheduled()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("same");
        await using var direct = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => AddCustomer(builder, topic));
        await using var scheduler = await StartPostgresBusAsync(topic, useOutbox: false);
        await using var outbox = await StartPostgresBusAsync(topic, useOutbox: true);
        var tombstone = new Tombstone<Customer>("customer-ü-42");
        var scheduled = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddSeconds(2) };

        // act
        await direct.Bus.PublishAsync(tombstone, TestToken);
        await scheduler.Bus.PublishAsync(tombstone, scheduled, TestToken);
        await outbox.Db.Outbox(outbox.Bus).PublishAsync(tombstone, TestToken);
        await outbox.Db.Outbox(outbox.Bus).PublishAsync(tombstone, scheduled, TestToken);
        await outbox.Db.SaveChangesAsync(TestToken);
        var records = kafka.Consume(topic, 4);

        // assert
        Assert.All(records, r => Assert.Null(r.Message.Value));
        Assert.All(records, r => Assert.Equal("customer-ü-42"u8.ToArray(), r.Message.Key));
        Assert.All(records, r => Assert.Equal(DescribeStableHeaders(records[0]), DescribeStableHeaders(r)));
        Assert.Equal(
            [
                "message-kind",
                "x-conversation-id",
                "x-correlation-id",
                "x-destination-address",
                "x-enclosed-message-types",
                "x-message-id",
                "x-message-type",
                "x-sent-at"
            ],
            records[0].Message.Headers.Select(h => h.Key).Order());
    }

    [Fact]
    public async Task PublishAsync_Should_ChooseThePartitionOfTheKey_When_ATombstoneIsPublished()
    {
        // arrange
        var keys = Enumerable.Range(0, 16).Select(i => $"customer-{i}").ToArray();
        var topic = KafkaFixture.CreateTopicName("partition");
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            transport => transport.DeclareTopic(topic).Partitions(8),
            builder => AddCustomer(builder, topic));

        // act
        foreach (var key in keys)
        {
            await bus.Bus.PublishAsync(new Customer(key), TestToken);
            await bus.Bus.PublishAsync(new Tombstone<Customer>(key), TestToken);
        }

        // assert
        var partitionsByKey = kafka
            .Consume(topic, keys.Length * 2)
            .GroupBy(r => Encoding.UTF8.GetString(r.Message.Key!), r => r.Partition.Value)
            .ToDictionary(g => g.Key, g => g.ToArray());
        Assert.All(keys, key => Assert.Equal(partitionsByKey[key][0], partitionsByKey[key][1]));
        Assert.True(partitionsByKey.Values.Select(p => p[0]).Distinct().Count() > 1);
    }

    [Fact]
    public async Task PublishAsync_Should_CreateOnlyTheTopicOfTheDeletedType_When_NothingIsConfigured()
    {
        // arrange
        await using var bus = await TestBus.StartAsync(kafka.BootstrapServers);

        // act
        await bus.Bus.PublishAsync(new Tombstone<UnregisteredAccount>("a"), TestToken);

        // assert
        var topic = bus.Runtime.Naming.GetPublishEndpointName(typeof(UnregisteredAccount));
        Assert.Equal([topic], bus.Transport.Topology.Topics.Select(t => t.Name));
        Assert.Null(Assert.Single(kafka.Consume(topic, 1)).Message.Value);
    }

    [Theory]
    [InlineData(DestinationSource.SendRouteOfTheDeletedType)]
    [InlineData(DestinationSource.SendRouteOfTheTombstone)]
    [InlineData(DestinationSource.EndpointOfTheSendOptions)]
    public async Task SendAsync_Should_UseTheDestination_When_ATombstoneHasOne(DestinationSource source)
    {
        // arrange
        var destination = KafkaFixture.CreateTopicName("destination");
        var other = KafkaFixture.CreateTopicName("other");
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder =>
            {
                builder.AddMessage<Customer>(m => m.Send(r => r.ToKafkaTopic(
                    source is DestinationSource.SendRouteOfTheDeletedType ? destination : other)));

                if (source is DestinationSource.SendRouteOfTheTombstone)
                {
                    builder.AddMessage<Tombstone<Customer>>(
                        m => m.Send(r => r.ToKafkaTopic(destination)));
                }
            });
        var options = source is DestinationSource.EndpointOfTheSendOptions
            ? new SendOptions { Endpoint = new Uri("kafka:t/" + destination) }
            : new SendOptions();

        // act
        await bus.Bus.SendAsync(new Tombstone<Customer>("a"), options, TestToken);

        // assert
        Assert.Null(Assert.Single(kafka.Consume(destination, 1)).Message.Value);
    }

    [Theory]
    [InlineData("publish")]
    [InlineData("send")]
    public async Task DispatchAsync_Should_UseKafka_When_TheTombstoneHasADestinationBesideAQueue(
        string operation)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("beside-a-queue");
        await using var bus = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder =>
            {
                // What the error of a tombstone that goes to a queue says to do.
                builder.AddMessage<Tombstone<Customer>>(m => m
                    .Publish(route => route.ToKafkaTopic(topic))
                    .Send(route => route.ToKafkaTopic(topic)));
                builder.AddEventHandler<CustomerHandler>();
                builder.AddInMemory();
            });
        var tombstone = new Tombstone<Customer>("a");

        // act
        await (operation == "publish"
            ? bus.Bus.PublishAsync(tombstone, TestToken)
            : bus.Bus.SendAsync(tombstone, TestToken));

        // assert
        Assert.Null(Assert.Single(kafka.Consume(topic, 1)).Message.Value);
    }

    [Theory]
    [InlineData("customer-ü")]
    [InlineData("")]
    public async Task Consume_Should_HandleTheTombstone_When_TheBusPublishedIt(string key)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("round-trip");
        var deletions = new Deletions();
        await using var bus = await StartStreamAsync(topic, deletions);

        // act
        await bus.Bus.PublishAsync(new Tombstone<Customer>(key), TestToken);
        await StreamBus.WaitUntilAsync(() => !deletions.All.IsEmpty);

        // assert
        var deletion = Assert.Single(deletions.All);
        Assert.Equal(key, deletion.Key);
        Assert.Equal(Encoding.UTF8.GetBytes(key), deletion.RecordKey);
    }

    [Fact]
    public async Task Consume_Should_ReportAnUnreadableRecord_When_TheKeyOfATombstoneIsNotUtf8()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("binary-key");
        var deletions = new Deletions();
        await using var bus = await StartStreamAsync(
            topic,
            deletions,
            stream => stream.DefaultMessageType<Customer>());

        // act
        await kafka.ProduceAsync(topic, 0, CreatePlainRecord([0x61, 0xFF], value: null));
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)?.Failure is not null);
        var failure = bus.Processor().GetAssignment(0)!.Failure;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        var unreadable = Assert.IsType<UnreadableMessageException>(failure);
        Assert.IsType<DecoderFallbackException>(unreadable.InnerException);
        Assert.Empty(deletions.All);
    }

    [Fact]
    public async Task Consume_Should_ReportAnUnreadableRecord_When_TheTypeOfATombstoneCannotBeRead()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("binary-type");
        var deletions = new Deletions();
        await using var bus = await StartStreamAsync(topic, deletions);
        var record = CreatePlainRecord("a"u8.ToArray(), value: null);
        record.Headers = [new Header(MessageHeaders.Transport.MessageType.Key, [0xFF])];

        // act
        await kafka.ProduceAsync(topic, 0, record);
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)?.Failure is not null);
        var failure = bus.Processor().GetAssignment(0)!.Failure;
        var passedOver = bus.StreamEndpoint().PassedOver;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.IsType<UnreadableMessageException>(failure);
        Assert.Equal(0, passedOver);
        Assert.Empty(deletions.All);
    }

    [Fact]
    public async Task Consume_Should_HandleTheTombstone_When_APlainProducerDeletesAKeyOfTheDefaultType()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("plain");
        var deletions = new Deletions();
        await using var bus = await StartStreamAsync(
            topic,
            deletions,
            stream => stream.DefaultMessageType<Customer>());

        // act
        await kafka.ProduceAsync(topic, 0, CreatePlainRecord("customer-42"u8.ToArray(), value: null));
        await StreamBus.WaitUntilAsync(() => !deletions.All.IsEmpty);

        // assert
        Assert.Equal("customer-42", Assert.Single(deletions.All).Key);
    }

    [Fact]
    public async Task Consume_Should_PassOverTheRecord_When_TheTombstoneHasNoKey()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("no-key");
        var deletions = new Deletions();
        await using var bus = await StartStreamAsync(
            topic,
            deletions,
            stream => stream.DefaultMessageType<Customer>());

        // act
        await kafka.ProduceAsync(
            topic,
            0,
            CreatePlainRecord(key: null, value: null),
            CreatePlainRecord("after"u8.ToArray(), value: null));
        await StreamBus.WaitUntilAsync(() => !deletions.All.IsEmpty);
        var passedOver = bus.StreamEndpoint().PassedOver;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal("after", Assert.Single(deletions.All).Key);
        Assert.Equal(1, passedOver);
        Assert.Equal(2, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task Consume_Should_NotDeleteTheKey_When_TheValueIsEmpty()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("empty");
        var deletions = new Deletions();
        await using var bus = await StartStreamAsync(
            topic,
            deletions,
            stream => stream.DefaultMessageType<Customer>().Handler<CustomerHandler>(),
            builder => builder.AddEventHandler<CustomerHandler>());

        // act
        await kafka.ProduceAsync(topic, 0, CreatePlainRecord("a"u8.ToArray(), value: []));
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)?.Failure is not null);
        var failure = bus.Processor().GetAssignment(0)!.Failure;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.IsType<UnreadableMessageException>(failure);
        Assert.Empty(deletions.All);
    }

    [Fact]
    public async Task DeadLetter_Should_KeepTheTombstone_When_ItsHandlerFails()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("dead");
        var errorTopic = $"{topic}_{topic}_error";
        var failing = new Deletions { Failure = new InvalidOperationException() };
        await using var bus = await StartStreamAsync(
            topic,
            failing,
            stream => stream.OnFailure(f => f.DeadLetter()));
        await bus.Bus.PublishAsync(new Tombstone<Customer>("customer-42"), TestToken);
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(topic, topic) == 1);
        var original = kafka.Consume(topic, 1)[0].Message;
        var copy = kafka.Consume(errorTopic, 1)[0].Message;
        var repaired = new Deletions();

        // act
        await using var repair = await StartStreamAsync(errorTopic, repaired);
        await StreamBus.WaitUntilAsync(() => !repaired.All.IsEmpty);

        // assert
        Assert.Null(copy.Value);
        Assert.Equal(original.Key, copy.Key);
        Assert.Equal(
            DescribeHeaders(original.Headers),
            DescribeHeaders(copy.Headers).Where(h => !h.StartsWith("fault-")));
        Assert.Equal("customer-42", Assert.Single(repaired.All).Key);
    }

    [Fact]
    public async Task PublishAsync_Should_KeepTheDeleteBehindTheUpdate_When_BothHaveOneOrderingKey()
    {
        // arrange
        var updates = KafkaFixture.CreateTopicName("updates");
        var deletes = KafkaFixture.CreateTopicName("deletes");
        await using var app = await StartPostgresBusAsync(
            updates,
            useOutbox: true,
            builder =>
            {
                builder.AddMessage<Customer>(m => m.UseOutboxOrderingKey<Customer>(c => c.Id));
                builder.AddMessage<Tombstone<Customer>>(m => m
                    .UseOutboxOrderingKey<Tombstone<Customer>>(t => t.Key)
                    .Publish(route => route.ToKafkaTopic(deletes)));
            });
        // The update cannot be sent, so it stays in the outbox.
        await kafka.DenyAsync(ResourceType.Topic, updates, AclOperation.Write);

        // act
        await app.Db.Outbox(app.Bus).PublishAsync(new Customer("a"), TestToken);
        await app.Db.SaveChangesAsync(TestToken);
        await app.Db.Outbox(app.Bus).PublishAsync(new Tombstone<Customer>("a"), TestToken);
        await app.Db.SaveChangesAsync(TestToken);
        // The delete of another key arrives when the outbox has gone past the one that it holds back.
        await app.Db.Outbox(app.Bus).PublishAsync(new Tombstone<Customer>("b"), TestToken);
        await app.Db.SaveChangesAsync(TestToken);
        // An attempt is visible when the outbox has stored the failure.
        await StreamBus.WaitUntilAsync(
            () => app.Db.Set<OutboxMessage>().AnyAsync(m => m.TimesSent > 0, TestToken));
        kafka.Consume(deletes, 1);
        var sentWhileHeld = await kafka.CountRecordsAsync(deletes);
        await kafka.AllowAsync(ResourceType.Topic, updates, AclOperation.Write);
        var update = kafka.Consume(updates, 1)[0].Message;
        var delete = kafka
            .Consume(deletes, 2)
            .Single(r => r.Message.Key!.AsSpan().SequenceEqual("a"u8))
            .Message;

        // assert
        Assert.Equal(1, sentWhileHeld);
        Assert.Null(delete.Value);
        Assert.True(update.Timestamp.UnixTimestampMs <= delete.Timestamp.UnixTimestampMs);
    }

    [Fact]
    public async Task StartAsync_Should_Fail_When_ImplicitBindingPutsATombstoneHandlerOnAQueue()
    {
        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TestBus.StartAsync(
                kafka.BootstrapServers,
                configureBus: builder =>
                {
                    builder.Services.AddSingleton(new Deletions());
                    builder.AddConsumer<CustomerDeletedConsumer>();
                    builder.AddInMemory();
                }));

        // assert
        Assert.Equal(
            "The handler 'CustomerDeletedConsumer' takes a tombstone and cannot consume a queue. Bind it "
            + "to a stream with 'Handler<T>()' or 'Consumer<T>()'.",
            error.Message);
    }

    private Task<TestBus> StartStreamAsync(
        string topic,
        Deletions deletions,
        Action<IKafkaStreamDescriptor>? configureStream = null,
        Action<IMessageBusHostBuilder>? configureBus = null)
        => TestBus.StartAsync(
            kafka.BootstrapServers,
            transport =>
            {
                var stream = transport
                    .Stream(topic, topic)
                    .Consumer<CustomerDeletedConsumer>()
                    .StartFrom(StreamPosition.Earliest);
                configureStream?.Invoke(stream);
            },
            builder =>
            {
                builder.Services.AddSingleton(deletions);
                builder.AddConsumer<CustomerDeletedConsumer>();
                AddCustomer(builder, topic);
                configureBus?.Invoke(builder);
            });

    private async Task<PostgresBus> StartPostgresBusAsync(
        string topic,
        bool useOutbox,
        Action<IMessageBusHostBuilder>? configureBus = null)
        => await PostgresBus.StartAsync(
            await postgres.CreateDatabaseAsync(),
            kafka.BootstrapServers,
            useOutbox,
            builder =>
            {
                AddCustomer(builder, topic);
                configureBus?.Invoke(builder);
            });

    private static void AddCustomer(IMessageBusHostBuilder builder, string topic)
        => builder.AddMessage<Customer>(m => m
            .UsePartitionKey<Customer>(c => c.Id)
            .Publish(route => route.ToKafkaTopic(topic)));

    private static Message<byte[]?, byte[]> CreatePlainRecord(byte[]? key, byte[]? value)
        => new() { Key = key, Value = value! };

    // Without the headers that differ from message to message.
    private static IEnumerable<string> DescribeStableHeaders(ConsumeResult<byte[]?, byte[]> record)
        => DescribeHeaders(record.Message.Headers)
            .Where(h => !h.StartsWith("x-message-id=")
                && !h.StartsWith("x-conversation-id=")
                && !h.StartsWith("x-correlation-id=")
                && !h.StartsWith("x-sent-at="))
            .Order();

    private static IEnumerable<string> DescribeHeaders(Confluent.Kafka.Headers headers)
        => headers.Select(h => $"{h.Key}={Convert.ToHexString(h.GetValueBytes() ?? [])}");

    public enum DestinationSource
    {
        SendRouteOfTheDeletedType,
        SendRouteOfTheTombstone,
        EndpointOfTheSendOptions
    }

    public sealed record Customer(string Id);

    public sealed record UnregisteredAccount;

    public sealed record Deletion(string Key, byte[]? RecordKey);

    public sealed class Deletions
    {
        public ConcurrentQueue<Deletion> All { get; } = new();

        public Exception? Failure { get; init; }
    }

    public sealed class CustomerDeletedConsumer(Deletions deletions) : IConsumer<Tombstone<Customer>>
    {
        public ValueTask ConsumeAsync(IConsumeContext<Tombstone<Customer>> context)
        {
            var record = context.Features.Get<StreamRecordFeature>()!;
            deletions.All.Enqueue(new Deletion(context.Message.Key, record.Key?.ToArray()));

            return deletions.Failure is { } failure ? throw failure : default;
        }
    }

    public sealed class CustomerHandler : IEventHandler<Customer>
    {
        public ValueTask HandleAsync(Customer message, CancellationToken cancellationToken) => default;
    }
}
