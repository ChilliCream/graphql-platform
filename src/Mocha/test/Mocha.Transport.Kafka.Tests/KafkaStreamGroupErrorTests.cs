using System.Runtime.CompilerServices;
using Confluent.Kafka;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaStreamGroupErrorTests(KafkaFixture kafka)
{
    [Fact]
    public async Task UnhealthyError_Should_HideAnErrorOfTheGroup_While_PartitionsAreOwned()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("owned");
        await kafka.CreateTopicAsync(topic);
        kafka.Commit(topic, topic, 0, 0);
        await using var proxy = new BrokerProxy(kafka.BootstrapServers, group: topic);
        proxy.FailsOffsetFetch = true;
        var clientFailed = new ClientLogHook(
            "Failed to fetch committed offsets",
            () => proxy.FailsOffsetFetch = false);

        // act
        await using var bus = await StreamBus.StartAsync(
            proxy.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            configureBus: clientFailed.Register);
        var consumer = bus.StreamEndpoint().Consumer!;
        await StreamBus.WaitUntilAsync(() => GroupErrorOf(consumer) is not null);

        // assert
        Assert.True(consumer.Processor.HasAssignments);
        Assert.Null(consumer.UnhealthyError);
    }

    [Fact]
    public async Task UnhealthyError_Should_NameTheLoss_Until_AnExpelledMemberHasJoinedAgain()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("expelled");
        await using var proxy = new BrokerProxy(kafka.BootstrapServers, group: topic);
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(proxy.BootstrapServers, topic, topic, recorder);
        await kafka.ProduceAsync(bus, topic, 0, "before");
        await recorder.NextAsync();
        var consumer = bus.StreamEndpoint().Consumer!;

        // act
        proxy.ExpelMember();
        await StreamBus.WaitUntilAsync(() => consumer.UnhealthyError is not null);
        var error = consumer.UnhealthyError!;
        var ownsPartitions = consumer.Processor.HasAssignments;
        proxy.LetJoin();
        await StreamBus.WaitUntilAsync(
            () => consumer.UnhealthyError is null && consumer.Processor.HasAssignments);

        // assert
        Assert.Equal((ErrorCode.Local_AssignmentLost, false), (error.Code, ownsPartitions));
    }

    private static Error? GroupErrorOf(KafkaStreamConsumer consumer) => GroupErrorField(consumer);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_groupError")]
    private static extern ref Error? GroupErrorField(KafkaStreamConsumer consumer);
}
