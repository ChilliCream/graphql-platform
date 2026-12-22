using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.EntityFrameworkCore;
using Mocha.Outbox;
using Mocha.Scheduling;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaPartitionKeyTests(KafkaFixture kafka, PostgresFixture postgres)
    : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task PublishAsync_Should_ProduceSameKeyBytes_When_DirectOutboxAndScheduled()
    {
        // arrange
        const string key = "2026-01-01T00:00:00Z/order-ü-💡";
        var topic = KafkaFixture.CreateTopicName();
        await using var direct = await StartBusAsync(topic);
        await using var scheduler = await StartPostgresBusAsync(topic, useOutbox: false);
        await using var outbox = await StartPostgresBusAsync(topic, useOutbox: true);
        var scheduled = new PublishOptions { ScheduledTime = DateTimeOffset.UtcNow.AddSeconds(2) };

        // act
        await direct.Bus.PublishAsync(new KeyedEvent(key, "direct"), TestToken);
        await scheduler.Bus.PublishAsync(new KeyedEvent(key, "scheduled"), scheduled, TestToken);
        await outbox.Db.Outbox(outbox.Bus).PublishAsync(new KeyedEvent(key, "outbox"), TestToken);
        await outbox.Db.Outbox(outbox.Bus).PublishAsync(
            new KeyedEvent(key, "scheduled-outbox"),
            scheduled,
            TestToken);
        await outbox.Db.SaveChangesAsync(TestToken);
        var records = kafka.Consume(topic, 4);

        // assert
        Assert.All(records, r => Assert.Equal(Encoding.UTF8.GetBytes(key), r.Message.Key));
        Assert.All(records, r => Assert.False(r.Message.Headers.TryGetLastBytes("partition-key", out _)));
        Assert.Equal(
            ["direct", "outbox", "scheduled", "scheduled-outbox"],
            records.Select(r => ReadOrigin(r.Message.Value)).Order());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public async Task PublishAsync_Should_KeepNullApartFromEmpty_When_ExtractorReturnsIt(string? key)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await StartBusAsync(topic);

        // act
        await bus.Bus.PublishAsync(new KeyedEvent(key, "keyed"), TestToken);

        // assert
        byte[]? expected = key is null ? null : [];
        var record = Assert.Single(kafka.Consume(topic, 1));
        Assert.Equal(expected, record.Message.Key);
    }

    [Fact]
    public async Task PublishAsync_Should_ChooseSamePartition_When_JavaProducerSendsSameKey()
    {
        // arrange
        var keys = Enumerable.Range(0, 24).Select(i => $"order-{i}").ToArray();
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await StartBusAsync(topic, partitions: 8);
        await kafka.ProduceWithJavaAsync(topic, keys);

        // act
        foreach (var key in keys)
        {
            await bus.Bus.PublishAsync(new KeyedEvent(key, "mocha"), TestToken);
        }

        // assert
        var partitionsByKey = kafka
            .Consume(topic, keys.Length * 2)
            .GroupBy(r => Encoding.UTF8.GetString(r.Message.Key!), r => r.Partition.Value)
            .ToDictionary(g => g.Key, g => g.ToArray());
        Assert.All(keys, key => Assert.Equal(partitionsByKey[key][0], partitionsByKey[key][1]));
        Assert.True(partitionsByKey.Values.Select(p => p[0]).Distinct().Count() > 1);
    }

    private Task<TestBus> StartBusAsync(string topic, int partitions = 1)
        => TestBus.StartAsync(
            kafka.BootstrapServers,
            transport => transport.DeclareTopic(topic).Partitions(partitions),
            builder => AddKeyedEvent(builder, topic));

    private static void AddKeyedEvent(IMessageBusHostBuilder builder, string topic)
        => builder.AddMessage<KeyedEvent>(m => m
            .UsePartitionKey<KeyedEvent>(e => e.Key)
            .Publish(route => route.ToKafkaTopic(topic)));

    private async Task<PostgresBus> StartPostgresBusAsync(string topic, bool useOutbox)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<OutboxDbContext>(options => options
            .UseNpgsql(connectionString)
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<OutboxDbContext>(ef =>
        {
            ef.UsePostgresScheduling();
            if (useOutbox)
            {
                ef.UsePostgresOutbox();
            }
        });
        AddKeyedEvent(builder, topic);
        builder.AddKafka(transport => transport.BootstrapServers(kafka.BootstrapServers));

        return await PostgresBus.StartAsync(services.BuildServiceProvider(), TestToken);
    }

    private static string ReadOrigin(byte[] body)
    {
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("Origin").GetString()!;
    }

    public sealed record KeyedEvent(string? Key, string Origin);

    /// <summary>
    /// A started bus with the hosted services that relay the outbox and the scheduled messages.
    /// </summary>
    private sealed class PostgresBus : IAsyncDisposable
    {
        private readonly ServiceProvider _provider;
        private readonly AsyncServiceScope _scope;
        private readonly IHostedService[] _hostedServices;

        private PostgresBus(ServiceProvider provider)
        {
            _provider = provider;
            _scope = provider.CreateAsyncScope();
            _hostedServices = provider.GetServices<IHostedService>().ToArray();
        }

        public IMessageBus Bus => _scope.ServiceProvider.GetRequiredService<IMessageBus>();

        public OutboxDbContext Db => _scope.ServiceProvider.GetRequiredService<OutboxDbContext>();

        public static async Task<PostgresBus> StartAsync(
            ServiceProvider provider,
            CancellationToken cancellationToken)
        {
            var bus = new PostgresBus(provider);
            await bus.Db.Database.EnsureCreatedAsync(cancellationToken);
            await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>())
                .StartAsync(cancellationToken);

            foreach (var hostedService in bus._hostedServices)
            {
                await hostedService.StartAsync(cancellationToken);
            }

            return bus;
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var hostedService in _hostedServices.Reverse())
            {
                await hostedService.StopAsync(CancellationToken.None);
            }

            await _scope.DisposeAsync();
            await _provider.DisposeAsync();
        }
    }

    public sealed class OutboxDbContext(DbContextOptions<OutboxDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            modelBuilder.AddPostgresScheduledMessages();
        }
    }
}
