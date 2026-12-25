using System.Text.Json;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaStreamTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Consume_Should_HandleEveryRecordInOrder_When_TheBuffersFill()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 3);
        var recorder = new StreamRecorder();
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.Handle = async _ => await start.Task;
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);

        // More than the buffer holds, so that every partition is paused and resumed.
        var names = Enumerable.Range(0, 120).Select(i => i.ToString().PadRight(256 * 1024, 'x')).ToArray();

        // act
        for (var partition = 0; partition < 3; partition++)
        {
            await kafka.ProduceAsync(bus, topic, partition, names);
        }

        await recorder.NextAsync(3);
        start.SetResult();
        await StreamBus.WaitUntilAsync(() => recorder.All.Count >= 360);
        await bus.Runtime.StopAsync(TestToken);

        // assert
        var handled = recorder.All.GroupBy(d => d.Partition).OrderBy(g => g.Key).ToArray();
        Assert.All(handled, group => Assert.Equal(names, group.Select(d => d.Name)));
        Assert.Equal(
            [120L, 120L, 120L],
            [
                kafka.GetCommitted(topic, topic, 0)!.Value,
                kafka.GetCommitted(topic, topic, 1)!.Value,
                kafka.GetCommitted(topic, topic, 2)!.Value
            ]);
    }

    [Fact]
    public async Task Consume_Should_ExposeTheRecord_When_TheBusPublishedIt()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureBus: builder => builder.AddMessage<StreamEvent>(m => m
                .UsePartitionKey<StreamEvent>(e => "key-ü")
                .Publish(route => route.ToKafkaTopic(topic))));

        // act
        await bus.Bus.PublishAsync(new StreamEvent("published"), TestToken);
        var delivery = await recorder.NextAsync();

        // assert
        var written = Assert.Single(kafka.Consume(topic, 1));
        Assert.Equal((topic, topic, 0, 0L), (delivery.Stream, delivery.Group, delivery.Partition, delivery.Offset));
        Assert.Equal("key-ü"u8.ToArray(), delivery.Key);
        Assert.Equal(written.Message.Timestamp.UnixTimestampMs, delivery.Timestamp!.Value.ToUnixTimeMilliseconds());
        Assert.NotEqual($"{topic}/0/0", delivery.MessageId);
    }

    [Fact]
    public async Task Consume_Should_NameTheMessageAfterTheRecord_When_ItHasNoMessageId()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);

        // act
        await kafka.ProduceAsync(bus, topic, 0, "first", "second");
        var deliveries = await recorder.NextAsync(2);

        // assert
        Assert.Equal([$"{topic}/0/0", $"{topic}/0/1"], deliveries.Select(d => d.MessageId));
        Assert.Null(deliveries[0].Key);
    }

    [Fact]
    public async Task Consume_Should_PassOverTheRecord_When_ItHasNoValue()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);

        // act
        await kafka.ProduceAsync(topic, 0, new Message<byte[]?, byte[]> { Key = [1], Value = null! });
        await kafka.ProduceAsync(bus, topic, 0, "after");
        var delivery = await recorder.NextAsync();
        var passedOver = bus.StreamEndpoint().PassedOver;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(1, delivery.Offset);
        Assert.Equal(1, passedOver);
        Assert.Equal(2, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task Consume_Should_UseTheDefaultType_When_APlainProducerSendsNoHeader()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.DefaultMessageType<StreamEvent>());
        var body = JsonSerializer.SerializeToUtf8Bytes(new StreamEvent("plain"));

        // act
        await kafka.ProduceAsync(topic, 0, new Message<byte[]?, byte[]> { Value = body });
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal("plain", delivery.Name);
    }

    [Fact]
    public async Task Consume_Should_UseTheDefaultType_When_TheTypeHeadersHaveZeroBytes()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.DefaultMessageType<StreamEvent>());
        var record = new Message<byte[]?, byte[]>
        {
            Value = JsonSerializer.SerializeToUtf8Bytes(new StreamEvent("plain")),
            Headers =
            [
                new Header(MessageHeaders.Transport.MessageType.Key, []),
                new Header(MessageHeaders.Transport.EnclosedMessageTypes.Key, [])
            ]
        };

        // act
        await kafka.ProduceAsync(topic, 0, record);
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal("plain", delivery.Name);
    }

    [Fact]
    public async Task Consume_Should_BlockThePartition_When_TheRecordCannotBeRead()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);
        var unreadable = bus.CreateRecord(new StreamEvent("unreadable"));
        unreadable.Headers.Add("x-sent-at", "yesterday"u8.ToArray());

        // act
        await kafka.ProduceAsync(topic, 0, unreadable, bus.CreateRecord(new StreamEvent("after")));
        await StreamBus.WaitUntilAsync(
            () => bus.Processor().GetAssignment(0)?.Failure is not null);
        var failure = bus.Processor().GetAssignment(0)!.Failure;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.IsType<UnreadableMessageException>(failure);
        Assert.IsType<FormatException>(failure.InnerException);
        Assert.Empty(recorder.All);
        Assert.Equal(0, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task Consume_Should_GoOn_When_ThePolicyDiscardsAnUnreadableRecord()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureBus: builder => builder.AddResilience(
                p => p.On<UnreadableMessageException>().Discard()));
        var unreadable = bus.CreateRecord(new StreamEvent("unreadable"));
        unreadable.Value = "{"u8.ToArray();

        // act
        await kafka.ProduceAsync(topic, 0, unreadable, bus.CreateRecord(new StreamEvent("after")));
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal(("after", 1L), (delivery.Name, delivery.Offset));
    }

    [Fact]
    public async Task Consume_Should_StartAtTheTime_When_StartFromNamesOne()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic);
        var time = DateTimeOffset.UtcNow;
        var recorder = new StreamRecorder();
        await using (var publisher = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<StreamEvent>(_ => { })))
        {
            var before = publisher.CreateRecord(new StreamEvent("before"));
            before.Timestamp = new Timestamp(time.AddMinutes(-10));
            var after = publisher.CreateRecord(new StreamEvent("after"));
            after.Timestamp = new Timestamp(time);
            await kafka.ProduceAsync(topic, 0, before, after);
        }

        // act
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.StartFrom(StreamPosition.At(time.AddMinutes(-1))));
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal("after", delivery.Name);
    }

    [Fact]
    public async Task Consume_Should_ReadANewPartitionFromItsStart_When_ItIsAddedWhileRunning()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic);
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.StartFrom(StreamPosition.Latest),
            transport => transport.ConfigureConsumer(c => c.TopicMetadataRefreshIntervalMs = 3000));
        await bus.WaitForPartitionAsync();

        // act
        await kafka.AddPartitionsAsync(topic, 2);
        await kafka.ProduceAsync(bus, topic, 1, "written-before-it-was-assigned");
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal((1, "written-before-it-was-assigned"), (delivery.Partition, delivery.Name));
    }

    [Fact]
    public async Task Consume_Should_KeepTheMember_When_AHandlerRunsLongerThanThePollInterval()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder
        {
            Handle = async delivery =>
            {
                if (delivery.Name == "slow")
                {
                    await Task.Delay(TimeSpan.FromSeconds(10), delivery.CancellationToken);
                }
            }
        };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: WithShortPollInterval);

        // act
        await kafka.ProduceAsync(bus, topic, 0, "slow", "after");
        var slow = await recorder.NextAsync();
        var assignment = bus.Processor().GetAssignment(0);

        // Past the poll interval, and while the handler still runs.
        await Task.Delay(TimeSpan.FromSeconds(9), TestToken);
        var members = await kafka.CountMembersAsync(topic);
        var after = await recorder.NextAsync();

        // assert
        Assert.Equal(1, members);
        Assert.Equal("after", after.Name);
        Assert.False(slow.CancellationToken.IsCancellationRequested);
        Assert.Same(assignment, bus.Processor().GetAssignment(0));
    }

    [Fact]
    public async Task Consume_Should_KeepTheMember_When_AllPartitionsAreBlocked()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic, partitions: 2);
        var recorder = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: WithShortPollInterval);
        await kafka.ProduceAsync(bus, topic, 0, "first");
        await kafka.ProduceAsync(bus, topic, 1, "second");
        await recorder.NextAsync(2);
        var first = bus.Processor().GetAssignment(0);
        var second = bus.Processor().GetAssignment(1);

        // act
        await Task.Delay(TimeSpan.FromSeconds(10), TestToken);

        // assert
        Assert.Same(first, bus.Processor().GetAssignment(0));
        Assert.Same(second, bus.Processor().GetAssignment(1));
        Assert.Equal(1, await kafka.CountMembersAsync(topic));
    }

    [Fact]
    public async Task Consume_Should_UseANewConsumer_When_TheConsumerFailsWithAFatalError()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);
        await kafka.ProduceAsync(bus, topic, 0, "before");
        await recorder.NextAsync();
        var consumer = bus.StreamEndpoint().Consumer!;
        var client = consumer.Client!;

        // act
        FatalProducerError.Raise(client);
        await StreamBus.WaitUntilAsync(() => consumer.UnhealthyError is not null);
        var error = consumer.UnhealthyError;
        await StreamBus.WaitUntilAsync(() => !ReferenceEquals(client, consumer.Client));
        await kafka.ProduceAsync(bus, topic, 0, "after");
        await StreamBus.WaitUntilAsync(() => recorder.All.Any(d => d.Name == "after"));
        await StreamBus.WaitUntilAsync(() => consumer.UnhealthyError is null);

        // assert
        Assert.True(error!.IsFatal);
    }

    [Fact]
    public async Task StopAsync_Should_LetARunningHandlerPublish_When_TheEndpointDrains()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var target = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: transport => transport.DeclareTopic(target),
            configureBus: builder => builder.AddMessage<Forwarded>(
                m => m.Publish(route => route.ToKafkaTopic(target))));
        var stopping = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        recorder.Handle = async _ =>
        {
            await stopping.Task;
            await bus.Bus.PublishAsync(new Forwarded("during-drain"), TestToken);
        };
        await kafka.ProduceAsync(bus, topic, 0, "drained");
        await recorder.NextAsync();

        // act
        var stop = bus.Runtime.StopAsync(TestToken).AsTask();
        await StreamBus.WaitUntilAsync(() => bus.StreamEndpoint().Consumer is null);
        stopping.SetResult();
        await stop;

        // assert
        Assert.Equal(1, kafka.GetCommitted(topic, topic));
        Assert.Equal(1, await kafka.CountRecordsAsync(target));
    }

    [Theory]
    [InlineData("", "billing", "A stream has an empty name.")]
    [InlineData("orders", " ", "The stream 'orders' has an empty group name.")]
    public async Task Stream_Should_Fail_When_NameOrGroupIsEmpty(string name, string group, string expected)
    {
        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TestBus.StartAsync(kafka.BootstrapServers, transport => transport.Stream(name, group)));

        // assert
        Assert.Equal(expected, error.Message);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_UseTheQueueHandler_When_TheTypeAlsoHasAStreamHandler(
        bool kafkaFirst,
        bool declareRoute)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var services = await StartNextToInMemoryAsync(
            kafkaFirst,
            topic,
            builder =>
            {
                builder.AddEventHandler<QueueHandler>();
                if (declareRoute)
                {
                    builder.AddMessage<StreamEvent>(m => m.Publish(_ => { }));
                }
            });
        var bus = services.CreateScope().ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StreamEvent("queued"), TestToken);
        var delivered = await services.GetRequiredService<QueueRecorder>().Received.Task.WaitAsync(
            TimeSpan.FromSeconds(30),
            TestToken);

        // assert
        Assert.Equal("queued", delivered);
        Assert.Equal(0, await kafka.CountRecordsAsync(topic));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GetPublishEndpoint_Should_UseTheFirstTransport_When_OnlyAStreamReadsTheType(
        bool kafkaFirst)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var services = await StartNextToInMemoryAsync(
            kafkaFirst,
            topic,
            builder => builder.AddMessage<StreamEvent>(m => m.Publish(_ => { })));
        var runtime = (MessagingRuntime)services.GetRequiredService<IMessagingRuntime>();

        // act
        var endpoint = runtime.GetPublishEndpoint(runtime.GetMessageType(typeof(StreamEvent)));

        // assert
        Assert.Equal(
            kafkaFirst ? typeof(KafkaMessagingTransport) : typeof(InMemoryMessagingTransport),
            endpoint.Transport.GetType());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_UseTheStream_When_TheRouteNamesTheTopic(bool kafkaFirst)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var services = await StartNextToInMemoryAsync(
            kafkaFirst,
            topic,
            builder =>
            {
                builder.AddEventHandler<QueueHandler>();
                builder.AddMessage<StreamEvent>(m => m.Publish(route => route.ToKafkaTopic(topic)));
            });
        var bus = services.CreateScope().ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StreamEvent("streamed"), TestToken);
        var delivery = await services.GetRequiredService<StreamRecorder>().NextAsync();

        // assert
        Assert.Equal("streamed", delivery.Name);
    }

    [Fact]
    public async Task Consume_Should_SkipNothing_When_ARecordIsWrittenWhileTheTimeIsLookedUp()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic);
        await using var publisher = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<StreamEvent>(_ => { }));
        var recorder = new StreamRecorder();

        // The client logs the answer before it acts on it, so this writes between the two requests.
        var answers = 0;
        var log = new ClientLogHook(
            "Received ListOffsetsResponse",
            () =>
            {
                if (Interlocked.Increment(ref answers) == 1)
                {
                    kafka.ProduceAsync(publisher, topic, 0, "between").GetAwaiter().GetResult();
                }
            });
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.StartFrom(StreamPosition.At(DateTimeOffset.UtcNow.AddMinutes(-1))),
            transport => transport.ConfigureConsumer(c => c.Debug = "protocol"),
            log.Register);

        // act
        await bus.WaitForPartitionAsync();
        await kafka.ProduceAsync(publisher, topic, 0, "after");
        var first = await recorder.NextAsync();

        // assert
        Assert.Equal("between", first.Name);
    }

    [Theory]
    // A byte of the value, which follows the 61 bytes of the batch header and which only the checksum tells.
    [InlineData("producer", true, 70, ErrorCode.Local_BadMsg)]
    // The length of the record, which leaves a batch that cannot be parsed.
    [InlineData("producer", true, 61, ErrorCode.Local_BadMsg)]
    // The version of the format.
    [InlineData("producer", false, 16, ErrorCode.Local_NotImplemented)]
    // A byte of the compressed records.
    [InlineData("gzip", false, 75, ErrorCode.Local_BadCompression)]
    public async Task Consume_Should_StopAtTheBatch_When_ItCannotBeRead(
        string compression,
        bool checkCrcs,
        int position,
        ErrorCode expected)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();

        // The broker compresses the batches as the topic says, or keeps those of the producer.
        await kafka.Admin.CreateTopicsAsync(
            [
                new TopicSpecification
                {
                    Name = topic,
                    NumPartitions = 1,
                    Configs = new Dictionary<string, string> { ["compression.type"] = compression }
                }
            ]);
        await using var publisher = await TestBus.StartAsync(
            kafka.BootstrapServers,
            configureBus: builder => builder.AddMessage<StreamEvent>(_ => { }));
        await kafka.ProduceAsync(publisher, topic, 0, "good");
        await kafka.ProduceAsync(publisher, topic, 0, "damaged");
        await kafka.ProduceAsync(publisher, topic, 0, "after");
        await kafka.DamageSecondBatchAsync(topic, position);
        var recorder = new StreamRecorder();

        // act
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: transport => transport.ConfigureConsumer(c =>
            {
                if (!checkCrcs)
                {
                    c.CheckCrcs = false;
                }
            }));

        // The partition is read again twice before this pause.
        await StreamBus.WaitUntilAsync(
            () => bus.Processor().GetAssignment(0) is { ReadPause.TotalSeconds: >= 4 });
        var failure = bus.Processor().GetAssignment(0)!.ReadFailure;
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(expected, Assert.IsType<ConsumeException>(failure).Error.Code);
        Assert.Equal(["good"], recorder.All.Select(d => d.Name));
        Assert.Equal(1, kafka.GetCommitted(topic, topic));
    }

    [Fact]
    public async Task Consume_Should_ReportThePartition_While_ThePermissionToReadTheTopicIsMissing()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder);
        await kafka.ProduceAsync(bus, topic, 0, "before");
        await recorder.NextAsync();
        var assignment = bus.Processor().GetAssignment(0)!;

        // act
        await kafka.DenyReadAsync(ResourceType.Topic, topic);
        await StreamBus.WaitUntilAsync(() => assignment.ReadFailure is not null);
        var failure = assignment.ReadFailure;
        await kafka.AllowReadAsync(ResourceType.Topic, topic);

        // Without a record, only the end of the partition shows that it is read again.
        await StreamBus.WaitUntilAsync(() => assignment.ReadFailure is null);
        await kafka.ProduceAsync(bus, topic, 0, "after");
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal(
            ErrorCode.TopicAuthorizationFailed,
            Assert.IsType<ConsumeException>(failure).Error.Code);
        Assert.Equal("after", delivery.Name);
    }

    [Fact]
    public async Task Consume_Should_CountEveryHeaderAgainstTheBuffer_When_ARecordHasMany()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var recorder = new StreamRecorder { Handle = async _ => await release.Task };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder);
        var record = bus.CreateRecord(new StreamEvent("headers"));

        for (var i = 0; i < 100; i++)
        {
            record.Headers.Add($"x-{i}", []);
        }

        // act
        await kafka.ProduceAsync(topic, 0, record);
        await recorder.NextAsync();
        var buffered = bus.Processor().GetAssignment(0)!.BufferedBytes;
        release.SetResult();

        // assert
        // The objects of a header take about 100 bytes, whatever it holds.
        Assert.InRange(buffered, 100 * 100, 100 * 200);
    }

    [Fact]
    public async Task StartAsync_Should_Throw_When_TheStreamEndpointWasStopped()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder());
        var endpoint = bus.StreamEndpoint();
        await endpoint.StopAsync(bus.Runtime, TestToken);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => endpoint.StartAsync(bus.Runtime, TestToken).AsTask());

        // assert
        Assert.Equal(
            $"The stream '{topic}' of the group '{topic}' was stopped and cannot "
            + "be started again.",
            error.Message);
    }

    [Fact]
    public async Task UnhealthyError_Should_NameTheFailure_Until_AConsumerCanBeCreated()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: transport => transport.AutoProvision(false));
        var consumer = bus.StreamEndpoint().Consumer!;

        // act
        await StreamBus.WaitUntilAsync(() => consumer.UnhealthyError is not null);
        var error = consumer.UnhealthyError!;
        await kafka.CreateTopicAsync(topic);
        await kafka.ProduceAsync(bus, topic, 0, "created");
        await recorder.NextAsync();
        await StreamBus.WaitUntilAsync(() => consumer.UnhealthyError is null);

        // assert
        Assert.Equal(ErrorCode.UnknownTopicOrPart, error.Code);
    }

    [Fact]
    public async Task UnhealthyError_Should_NameTheFailure_Until_EveryMemberHasJoinedTheGroup()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.DenyReadAsync(ResourceType.Group, topic);
        await using var first = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder());
        await using var second = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder());
        KafkaStreamConsumer[] consumers =
            [first.StreamEndpoint().Consumer!, second.StreamEndpoint().Consumer!];

        // act
        await StreamBus.WaitUntilAsync(() => consumers.All(c => c.UnhealthyError is not null));
        var errors = consumers.Select(c => c.UnhealthyError!.Code).ToArray();
        await kafka.AllowReadAsync(ResourceType.Group, topic);

        // The topic has one partition, so one of the members works without owning any.
        await StreamBus.WaitUntilAsync(
            () => consumers.All(c => c.UnhealthyError is null)
                && consumers.Count(c => c.Processor.HasAssignments) == 1);

        // assert
        Assert.Equal(
            [ErrorCode.GroupAuthorizationFailed, ErrorCode.GroupAuthorizationFailed],
            errors);
    }

    [Fact]
    public async Task UnhealthyError_Should_BeCleared_When_ANewConsumerHasNoTrafficFor30Seconds()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder());
        await bus.WaitForPartitionAsync();
        var consumer = bus.StreamEndpoint().Consumer!;
        var client = consumer.Client!;

        // act
        FatalProducerError.Raise(client);
        await StreamBus.WaitUntilAsync(() => !ReferenceEquals(client, consumer.Client));
        var errorOfTheNewConsumer = consumer.UnhealthyError;
        await StreamBus.WaitUntilAsync(() => consumer.UnhealthyError is null);

        // assert
        Assert.True(errorOfTheNewConsumer!.IsFatal);
    }

    [Fact]
    public async Task Consume_Should_ReadALaterPartitionFromItsStart_When_TheConsumerWasReplaced()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await kafka.CreateTopicAsync(topic);
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            stream => stream.StartFrom(StreamPosition.Latest));
        await bus.WaitForPartitionAsync();

        // The client looks for new partitions every 5 minutes, so only the new consumer sees this one.
        await kafka.AddPartitionsAsync(topic, 2);
        await kafka.ProduceAsync(bus, topic, 1, "written-before-the-replacement");

        // act
        FatalProducerError.Raise(bus.StreamEndpoint().Consumer!.Client!);
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal((1, "written-before-the-replacement"), (delivery.Partition, delivery.Name));
    }

    [Fact]
    public async Task StopAsync_Should_KeepTheMember_When_TheDrainOutlastsThePollInterval()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        var recorder = new StreamRecorder
        {
            Handle = static async delivery =>
                await Task.Delay(TimeSpan.FromSeconds(12), delivery.CancellationToken)
        };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            configureTransport: WithShortPollInterval);
        await kafka.ProduceAsync(bus, topic, 0, "slow");
        await recorder.NextAsync();

        // act
        await bus.Runtime.StopAsync(TestToken);

        // assert
        Assert.Equal(1, kafka.GetCommitted(topic, topic));
    }

    private static void WithShortPollInterval(IKafkaMessagingTransportDescriptor transport)
        => transport.ConfigureConsumer(c =>
        {
            c.MaxPollIntervalMs = 7000;
            c.SessionTimeoutMs = 6000;
            c.HeartbeatIntervalMs = 500;
        });

    // A stream handler for the topic, next to an in-memory transport.
    private async Task<ServiceProvider> StartNextToInMemoryAsync(
        bool kafkaFirst,
        string topic,
        Action<IMessageBusHostBuilder> configureBus)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<StreamRecorder>();
        services.AddSingleton<QueueRecorder>();
        var builder = services.AddMessageBus();
        builder.AddConsumer<StreamEventConsumer>();
        configureBus(builder);

        void AddStreams()
            => builder.AddKafka(transport =>
            {
                transport.BootstrapServers(kafka.BootstrapServers);
                transport
                    .Stream(topic, topic)
                    .Consumer<StreamEventConsumer>()
                    .StartFrom(StreamPosition.Earliest);
            });

        if (kafkaFirst)
        {
            AddStreams();
            builder.AddInMemory();
        }
        else
        {
            builder.AddInMemory();
            AddStreams();
        }

        var provider = services.BuildServiceProvider();
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(TestToken);

        return provider;
    }

    public sealed record Forwarded(string Name);

    public sealed class QueueRecorder
    {
        public TaskCompletionSource<string> Received { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class QueueHandler(QueueRecorder recorder) : IEventHandler<StreamEvent>
    {
        public ValueTask HandleAsync(StreamEvent message, CancellationToken cancellationToken)
        {
            recorder.Received.TrySetResult(message.Name);
            return default;
        }
    }
}
