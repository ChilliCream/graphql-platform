using System.Diagnostics;
using System.Text;
using Confluent.Kafka;
using Confluent.Kafka.Admin;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Mocha.Hosting;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaStreamDeadLetterTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task DeadLetter_Should_CopyTheRecordByteForByte_When_ItCannotBeRead()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("copy");
        var errorTopic = $"{topic}_{topic}_error";
        await using var bus = await StartDeadLetteringAsync(topic, new StreamRecorder());
        var record = bus.CreateRecord(new StreamEvent("ignored"));
        record.Key = [0xff, 0x00, 0x01];
        record.Value = "{not json"u8.ToArray();
        record.Headers.Add("x-tag", "first"u8.ToArray());
        record.Headers.Add("x-tag", null);
        record.Headers.Add("x-tag", [0xfe]);
        record.Timestamp = new Timestamp(DateTime.UtcNow.AddDays(-2));
        var startedAt = DateTime.UtcNow.AddMinutes(-1);

        // act
        await kafka.ProduceAsync(topic, 0, record);
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(topic, topic) == 1);
        var copy = kafka.Consume(errorTopic, 1)[0].Message;

        // assert
        Assert.Equal(record.Key, copy.Key);
        Assert.Equal(record.Value, copy.Value);
        Assert.Equal(
            [
                .. Describe(record.Headers),
                ("fault-exception-type", Hex("Mocha.UnreadableMessageException")),
                ("fault-message", "?"),
                ("fault-stack-trace", "?"),
                ("fault-timestamp", "?"),
                ("fault-stream", Hex(topic)),
                ("fault-group", Hex(topic)),
                ("fault-partition", Hex("0")),
                ("fault-offset", Hex("0"))
            ],
            Describe(copy.Headers)
                .Select(h => h.Key is "fault-message" or "fault-stack-trace" or "fault-timestamp"
                    ? (h.Key, "?")
                    : h));
        Assert.InRange(copy.Timestamp.UtcDateTime, startedAt, DateTime.UtcNow.AddMinutes(1));
    }

    [Fact]
    public async Task DeadLetter_Should_KeepTheRecordReadable_When_TheErrorTopicIsAStream()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("replay");
        var failing = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var bus = await StartDeadLetteringAsync(topic, failing);
        await kafka.ProduceAsync(bus, topic, 0, "placed");
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(topic, topic) == 1);
        var recorder = new StreamRecorder();

        // act
        await using var repair = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            $"{topic}_{topic}_error",
            topic + "-repair",
            recorder);
        var delivery = await recorder.NextAsync();

        // assert
        Assert.Equal("placed", delivery.Name);
    }

    [Theory]
    [InlineData("client", 2_000_000)]
    [InlineData("broker", 10_000)]
    public async Task DeadLetter_Should_LeaveOutTheDetails_When_TheCopyIsTooLargeWithThem(
        string refusedBy,
        int messageLength)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("large-" + refusedBy);
        var errorTopic = $"{topic}_{topic}_error";

        if (refusedBy == "broker")
        {
            await kafka.Admin.CreateTopicsAsync(
                [
                    new TopicSpecification
                    {
                        Name = errorTopic,
                        NumPartitions = 1,
                        Configs = new Dictionary<string, string> { ["max.message.bytes"] = "3000" }
                    }
                ]);
        }

        var failing = new StreamRecorder
        {
            Handle = _ => throw new InvalidOperationException(new string('x', messageLength))
        };
        await using var bus = await StartDeadLetteringAsync(topic, failing);

        // act
        await kafka.ProduceAsync(bus, topic, 0, "placed");
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(topic, topic) == 1);
        var copy = kafka.Consume(errorTopic, 1)[0].Message;

        // assert
        Assert.Equal(
            [
                MessageHeaders.Transport.MessageType.Key,
                "x-content-type",
                "fault-exception-type",
                "fault-timestamp",
                "fault-stream",
                "fault-group",
                "fault-partition",
                "fault-offset"
            ],
            copy.Headers.Select(h => h.Key));
        Assert.Single(failing.All);
    }

    [Theory]
    [InlineData("invalid name")]
    [InlineData("not provisioned")]
    [InlineData("cannot be created")]
    [InlineData("cannot be described")]
    public async Task StartAsync_Should_Throw_When_ANeededErrorTopicCannotBeUsed(string problem)
    {
        // arrange
        var setup = await ArrangeErrorTopicAsync(problem);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StreamBus.StartAsync(
                kafka.BootstrapServers,
                setup.Topic,
                setup.Group,
                new StreamRecorder(),
                s => s.OnFailure(f => f.DeadLetter()),
                setup.ConfigureTransport));

        // assert
        Assert.Equal(
            $"The stream '{setup.Topic}' of the group '{setup.Group}' needs the error topic "
            + $"'{setup.ErrorTopic}', {setup.Reason}",
            exception.Message);
    }

    [Theory]
    [InlineData("invalid name")]
    [InlineData("not provisioned")]
    [InlineData("cannot be created")]
    [InlineData("cannot be described")]
    public async Task StartAsync_Should_WarnOnce_When_AnUnneededErrorTopicCannotBeUsed(string problem)
    {
        // arrange
        var setup = await ArrangeErrorTopicAsync(problem);
        var warnings = 0;
        var hook = new ClientLogHook($"The error topic '{setup.ErrorTopic}' of", () => warnings++);

        // act
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            setup.Topic,
            setup.Group,
            new StreamRecorder(),
            configureTransport: setup.ConfigureTransport,
            configureBus: hook.Register);

        // assert
        Assert.True(bus.StreamEndpoint().IsStarted);
        Assert.Equal(1, warnings);
    }

    [Fact]
    public async Task StartAsync_Should_Throw_When_ARuleDeadLettersAndTheErrorTopicIsMissing()
    {
        // arrange
        var setup = await ArrangeErrorTopicAsync("not provisioned");

        // act & assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => StreamBus.StartAsync(
                kafka.BootstrapServers,
                setup.Topic,
                setup.Group,
                new StreamRecorder(),
                configureTransport: setup.ConfigureTransport,
                configureBus: b => b.AddResilience(p => p.On<TimeoutException>().DeadLetter())));
        Assert.Null(kafka.GetPartitionCount(setup.ErrorTopic));
    }

    [Fact]
    public async Task StartAsync_Should_CreateTheErrorTopic_When_TheTransportBindsExplicitly()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("explicit");

        // act
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            configureTransport: t => t.BindExplicitly());

        // assert
        await StreamBus.WaitUntilAsync(() => kafka.GetPartitionCount($"{topic}_{topic}_error") is > 0);
    }

    [Fact]
    public async Task StartAsync_Should_WarnAndStart_When_TheBrokerDoesNotAnswerForTheErrorTopic()
    {
        // arrange
        var warnings = 0;
        var hook = new ClientLogHook("exists, because the broker did not answer", () => warnings++);

        // act
        await using var bus = await StreamBus.StartAsync(
            "localhost:1",
            "orders",
            "billing",
            new StreamRecorder(),
            s => s.OnFailure(f => f.DeadLetter()),
            t => t.AutoProvision(false),
            hook.Register);

        // assert
        Assert.True(bus.StreamEndpoint().IsStarted);
        Assert.Equal(1, warnings);
    }

    [Fact]
    public async Task StartAsync_Should_FindTheErrorTopic_When_TheFirstMetadataAnswersNameNoController()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("hidden");
        var errorTopic = $"{topic}_{topic}_error";
        await kafka.CreateTopicAsync(topic);
        await kafka.CreateTopicAsync(errorTopic);
        await using var proxy = new BrokerProxy(kafka.BootstrapServers, group: topic)
        {
            // The last request starts after 6 seconds and must find the controller.
            ControllerHiddenFor = TimeSpan.FromSeconds(2)
        };
        var warnings = 0;
        var hook = new ClientLogHook("exists, because the broker did not answer", () => warnings++);

        // act
        await using var bus = await StreamBus.StartAsync(
            proxy.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            s => s.OnFailure(f => f.DeadLetter()),
            t => t.AutoProvision(false),
            hook.Register);

        // assert
        Assert.True(proxy.HiddenControllers > 0);
        Assert.Equal(0, warnings);
        Assert.True(bus.Transport.Topology.Topics.Single(t => t.Name == errorTopic).IsProvisioned);
    }

    [Fact]
    public async Task CheckHealth_Should_ReportThePartition_While_TheCopyCannotBeWritten()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("denied-copy");
        var errorTopic = $"{topic}_{topic}_error";
        var failing = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            failing,
            s => s.OnFailure(f => f.DeadLetter()),
            configureBus: b => b.Services.AddHealthChecks().AddMessageBus());
        var healthChecks = bus.Runtime.Services.GetApplicationServices()
            .GetRequiredService<HealthCheckService>();
        var healthy = await healthChecks.CheckHealthAsync(TestToken);
        await kafka.DenyAsync(ResourceType.Topic, errorTopic, AclOperation.Write);

        // act
        await kafka.ProduceAsync(bus, topic, 0, "placed");
        IReadOnlyList<MessageBusHealthFailure> failures = [];
        await StreamBus.WaitUntilAsync(
            async () => (failures = await bus.CheckHealthAsync()).Count > 0);
        var unhealthy = await healthChecks.CheckHealthAsync(TestToken);
        await kafka.AllowAsync(ResourceType.Topic, errorTopic, AclOperation.Write);
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(topic, topic) == 1);

        // assert
        Assert.Equal(
            (HealthStatus.Healthy, HealthStatus.Unhealthy),
            (healthy.Status, unhealthy.Status));
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    $"kafka/{topic}/{topic}/0",
                    $"The dead-letter copy of offset 0 of '{topic}' partition 0 cannot be written for the "
                    + $"group '{topic}': 'Confluent.Kafka.ProduceException'.")
            ],
            failures);
        Assert.Empty(await bus.CheckHealthAsync());
        Assert.Single(failing.All);
    }

    [Fact]
    public async Task CheckHealth_Should_ReportTheEndpoint_Until_TheEndpointIsStopped()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("unhealthy");
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            configureTransport: t => t.AutoProvision(false));
        await StreamBus.WaitUntilAsync(() => bus.StreamEndpoint().Consumer!.UnhealthyError is not null);

        // act
        var whileItRuns = await bus.CheckHealthAsync();
        await bus.Runtime.StopAsync(TestToken);
        var afterwards = await bus.CheckHealthAsync();

        // assert
        Assert.Equal(
            new MessageBusHealthFailure(
                $"kafka/{topic}/{topic}",
                $"The consumer of '{topic}' for the group '{topic}' cannot work: 'UnknownTopicOrPart'."),
            Assert.Single(whileItRuns));
        Assert.Equal([new MessageBusHealthFailure("kafka", "Transport 'kafka' is not started.")], afterwards);
    }

    [Fact]
    public async Task Release_Should_DeadLetterTheBlockedRecord_When_TheConfigurationIsReloaded()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("release");
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var failing = new StreamRecorder { Handle = static _ => throw new InvalidOperationException() };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            failing,
            configureBus: b => b.Services.Configure<StreamOptions>(configuration));
        await kafka.ProduceAsync(bus, topic, 0, "placed");
        await failing.NextAsync();
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)!.Failure is not null);

        // act
        configuration["ReleasedRecords:0:Stream"] = topic;
        configuration["ReleasedRecords:0:Group"] = topic;
        configuration["ReleasedRecords:0:Partition"] = "0";
        configuration["ReleasedRecords:0:Offset"] = "0";
        configuration.Reload();
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(topic, topic) == 1);

        // assert
        Assert.Equal(1, await kafka.CountRecordsAsync($"{topic}_{topic}_error"));
    }

    [Fact]
    public async Task CheckHealth_Should_ReportTheEndpoint_When_TheConsumerCannotBeCreated()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("no-consumer");
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            configureTransport: t => t.ConfigureConsumer(c => c.Set("unknown.setting", "x")));
        await StreamBus.WaitUntilAsync(() => bus.StreamEndpoint().Consumer!.UnhealthyError is not null);

        // act
        var failures = await bus.CheckHealthAsync();

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    $"kafka/{topic}/{topic}",
                    $"The consumer of '{topic}' for the group '{topic}' cannot work: 'Local_Fail'.")
            ],
            failures);
    }

    [Fact]
    public async Task StartAsync_Should_AskForAllErrorTopicsAtOnce_When_TheBrokerDoesNotAnswer()
    {
        // arrange
        var watch = Stopwatch.StartNew();

        // act
        await using var bus = await TestBus.StartAsync(
            "localhost:1",
            transport =>
            {
                transport.AutoProvision(false);

                for (var i = 0; i < 4; i++)
                {
                    transport
                        .Stream($"orders-{i}", "billing")
                        .Consumer<StreamEventConsumer>()
                        .StartFrom(StreamPosition.Earliest);
                }
            },
            builder =>
            {
                builder.Services.AddSingleton(new StreamRecorder());
                builder.AddConsumer<StreamEventConsumer>();
            });
        watch.Stop();

        // assert
        // One question waits 10 seconds for its answer, so one after another takes 40.
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(30), $"The start took {watch.Elapsed}.");
    }

    [Fact]
    public async Task StartAsync_Should_ThrowTheFailureOfOneEndpoint_When_SeveralErrorTopicsCannotBeUsed()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("several");
        string[] groups = ["billing:eu", "shipping:eu"];

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => TestBus.StartAsync(
                kafka.BootstrapServers,
                transport =>
                {
                    foreach (var group in groups)
                    {
                        transport
                            .Stream(topic, group)
                            .Consumer<StreamEventConsumer>()
                            .StartFrom(StreamPosition.Earliest)
                            .OnFailure(f => f.DeadLetter());
                    }
                },
                builder =>
                {
                    builder.Services.AddSingleton(new StreamRecorder());
                    builder.AddConsumer<StreamEventConsumer>();
                }));

        // assert
        Assert.Contains(
            exception.Message,
            groups.Select(
                group => $"The stream '{topic}' of the group '{group}' needs the error topic "
                    + $"'{topic}_{group}_error', which is not a valid Kafka topic name."));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task StartAsync_Should_LeaveTheErrorTopicAlone_When_TheHostOnlyDispatches(bool autoProvision)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("dispatch-only");
        await kafka.CreateTopicAsync(topic);

        // act
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            s => s.OnFailure(f => f.DeadLetter()),
            t =>
            {
                t.AutoProvision(autoProvision);
                t.ModifyOptions(o => o.RuntimeMode = MessagingRuntimeMode.DispatchOnly);
            });

        // assert
        Assert.Null(kafka.GetPartitionCount($"{topic}_{topic}_error"));
    }

    [Fact]
    public async Task Release_Should_BeIgnored_When_TheErrorTopicNameIsInvalid()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("no-release");
        var group = topic + ":eu";
        var configuration = new ConfigurationBuilder().AddInMemoryCollection().Build();
        var fails = true;
        var recorder = new StreamRecorder
        {
            Handle = _ => Volatile.Read(ref fails) ? throw new InvalidOperationException() : default
        };
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            group,
            recorder,
            configureBus: b => b.Services.Configure<StreamOptions>(configuration));
        await kafka.ProduceAsync(bus, topic, 0, "placed");
        await recorder.NextAsync();
        await StreamBus.WaitUntilAsync(() => bus.Processor().GetAssignment(0)!.Failure is not null);

        // act
        configuration["ReleasedRecords:0:Stream"] = topic;
        configuration["ReleasedRecords:0:Group"] = group;
        configuration["ReleasedRecords:0:Partition"] = "0";
        configuration["ReleasedRecords:0:Offset"] = "0";
        configuration.Reload();
        Volatile.Write(ref fails, false);
        await StreamBus.WaitUntilAsync(() => kafka.GetCommitted(group, topic) == 1);

        // assert
        // The handler ran again, which it does not after a release.
        Assert.Equal(2, recorder.All.Count);
    }

    [Fact]
    public async Task Lag_Should_BeZero_When_ATransactionWasReadToItsEndAndAnotherIsOpen()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("transaction");
        var recorder = new StreamRecorder();
        await using var bus = await StreamBus.StartAsync(kafka.BootstrapServers, topic, topic, recorder);
        using var producer = new ProducerBuilder<byte[]?, byte[]>(
                new ProducerConfig
                {
                    BootstrapServers = kafka.BootstrapServers,
                    TransactionalId = topic
                })
            .Build();
        producer.InitTransactions(TimeSpan.FromSeconds(30));
        producer.BeginTransaction();
        await producer.ProduceAsync(topic, bus.CreateRecord(new StreamEvent("committed")), TestToken);
        producer.CommitTransaction();
        await recorder.NextAsync();
        producer.BeginTransaction();
        await producer.ProduceAsync(topic, bus.CreateRecord(new StreamEvent("open")), TestToken);

        // act
        // The end is looked up every 15 seconds.
        StreamPartitionStatus status = default;
        await StreamBus.WaitUntilAsync(() =>
        {
            status = bus.Processor().GetPartitions().Single().Status;

            return status.End is not null && status.Position == status.End;
        });

        // assert
        // The record and the marker of the committed transaction, and nothing of the open one.
        Assert.Equal((2L, 2L), (status.Position, status.End));
        Assert.Null(status.UnreadSince);
        producer.AbortTransaction();
    }

    [Fact]
    public async Task Consume_Should_TagTheReceiveSpan_With_TheOffsetOfKafka()
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName("span");
        var span = new TaskCompletionSource<Activity>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var listener = new ActivityListener
        {
            ShouldListenTo = static source => source.Name.StartsWith("Mocha", StringComparison.Ordinal),
            Sample = static (ref ActivityCreationOptions<ActivityContext> _)
                => ActivitySamplingResult.AllData,
            ActivityStopped = activity =>
            {
                if (activity.GetTagItem("messaging.kafka.offset") is not null
                    && Equals(activity.GetTagItem("messaging.consumer.group.name"), topic))
                {
                    span.TrySetResult(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);
        await using var bus = await StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            new StreamRecorder(),
            configureBus: b => b.AddInstrumentation());

        // act
        await kafka.ProduceAsync(bus, topic, 0, "placed");
        var activity = await span.Task.WaitAsync(TimeSpan.FromSeconds(60), TestToken);

        // assert
        Assert.Equal(
            ("0", 0L),
            (activity.GetTagItem("messaging.destination.partition.id"),
                activity.GetTagItem("messaging.kafka.offset")));
    }

    private Task<TestBus> StartDeadLetteringAsync(string topic, StreamRecorder recorder)
        => StreamBus.StartAsync(
            kafka.BootstrapServers,
            topic,
            topic,
            recorder,
            s => s.OnFailure(f => f.DeadLetter()));

    private async Task<ErrorTopicSetup> ArrangeErrorTopicAsync(string problem)
    {
        var topic = KafkaFixture.CreateTopicName("error");
        var group = problem == "invalid name" ? topic + ":eu" : topic;
        var errorTopic = $"{topic}_{group}_error";
        Action<IKafkaMessagingTransportDescriptor>? configureTransport = null;
        var reason = "which cannot be used.";
        await kafka.CreateTopicAsync(topic);

        switch (problem)
        {
            case "invalid name":
                reason = "which is not a valid Kafka topic name.";
                break;

            case "not provisioned":
                configureTransport = static t => t.AutoProvision(false);
                reason = "which does not exist and is not provisioned.";
                break;

            case "cannot be created":
                // The broker refuses a name that only differs from another by '.' and '_'.
                await kafka.CreateTopicAsync($"{topic}.{group}.error");
                break;

            default:
                await kafka.DenyAsync(ResourceType.Topic, errorTopic, AclOperation.Describe);
                break;
        }

        return new ErrorTopicSetup(topic, group, errorTopic, configureTransport, reason);
    }

    private static IEnumerable<(string Key, string? Value)> Describe(Confluent.Kafka.Headers headers)
        => headers.Select(h => (h.Key, h.GetValueBytes() is { } value ? Convert.ToHexString(value) : null));

    private static string Hex(string value) => Convert.ToHexString(Encoding.UTF8.GetBytes(value));

    private sealed record ErrorTopicSetup(
        string Topic,
        string Group,
        string ErrorTopic,
        Action<IKafkaMessagingTransportDescriptor>? ConfigureTransport,
        string Reason);
}
