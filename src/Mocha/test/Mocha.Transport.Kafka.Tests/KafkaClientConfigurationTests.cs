using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaClientConfigurationTests
{
    public static TheoryData<string, string?> ProducerSettings()
        => new()
        {
            { "enable.idempotence", "false" },
            { "acks", "1" },
            { "request.required.acks", "0" },
            { "topic.acks", "1" },
            { "partitioner", "consistent_random" },
            { "topic.partitioner", "consistent" },
            { "transactional.id", "my-producer" },
            { "dotnet.producer.enable.background.poll", "false" },
            { "dotnet.producer.enable.delivery.reports", "false" },
            { "acks", null }
        };

    public static TheoryData<string, string?> ConsumerSettings()
        => new()
        {
            { "enable.auto.commit", "true" },
            { "enable.auto.offset.store", "true" },
            { "auto.offset.reset", "earliest" },
            { "enable.partition.eof", "false" },
            { "topic.auto.offset.reset", "latest" },
            { "group.id", "my-group" },
            { "partition.assignment.strategy", "range" },
            { "group.protocol", "consumer" },
            { "enable.auto.commit", null }
        };

    [Theory]
    [MemberData(nameof(ProducerSettings))]
    public void Build_Should_Throw_When_ProducerCallbackChangesOwnedSetting(string setting, string? value)
    {
        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => Build(t => t.ConfigureProducer(c => c.Set(setting, value))));

        // assert
        Assert.Equal(
            $"'ConfigureProducer' must not change the setting '{setting}', which the Kafka transport owns.",
            exception.Message);
    }

    [Theory]
    [MemberData(nameof(ConsumerSettings))]
    public void Build_Should_Throw_When_ConsumerCallbackChangesOwnedSetting(string setting, string? value)
    {
        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => Build(t => t.ConfigureConsumer(c => c.Set(setting, value))));

        // assert
        Assert.Equal(
            $"'ConfigureConsumer' must not change the setting '{setting}', which the Kafka transport owns.",
            exception.Message);
    }

    [Fact]
    public void Build_Should_Throw_When_CallbackRemovesOwnedSetting()
    {
        // act
        var exception = Assert.Throws<InvalidOperationException>(
            () => Build(t => t.ConfigureProducer(c => c.Acks = null)));

        // assert
        Assert.Equal(
            "'ConfigureProducer' must not change the setting 'acks', which the Kafka transport owns.",
            exception.Message);
    }

    [Fact]
    public void Build_Should_Succeed_When_CallbacksSetOwnedSettingsToTheirValues()
    {
        // act
        var exception = Record.Exception(() => Build(t => t
            .ConfigureProducer(c =>
            {
                c.EnableIdempotence = true;
                c.Acks = Acks.All;
                c.Partitioner = Partitioner.Murmur2Random;
                c.LingerMs = 20;
            })
            .ConfigureConsumer(c =>
            {
                c.EnableAutoCommit = false;
                c.EnableAutoOffsetStore = false;
                c.AutoOffsetReset = AutoOffsetReset.Error;
                c.PartitionAssignmentStrategy = PartitionAssignmentStrategy.CooperativeSticky;
                c.GroupProtocol = GroupProtocol.Classic;
                c.SessionTimeoutMs = 30000;
            })));

        // assert
        Assert.Null(exception);
    }

    [Fact]
    public void Build_Should_Throw_When_BootstrapServersAreMissing()
    {
        // arrange
        var builder = new ServiceCollection().AddLogging().AddMessageBus().AddKafka(_ => { });
        using var provider = builder.Services.BuildServiceProvider();

        // act
        var exception = Assert.Throws<InvalidOperationException>(
            provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            "The Kafka transport 'kafka' has no bootstrap servers. Call 'BootstrapServers'.",
            exception.Message);
    }

    private static void Build(Action<IKafkaMessagingTransportDescriptor> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddMessageBus().AddKafka(transport =>
        {
            transport.BootstrapServers("localhost:9092");
            configure(transport);
        });

        var provider = services.BuildServiceProvider();
        try
        {
            provider.GetRequiredService<IMessagingRuntime>();
        }
        finally
        {
            provider.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }
}
