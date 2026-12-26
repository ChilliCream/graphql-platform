using System.Diagnostics.Metrics;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Tests.Streams;

public sealed class StreamMetricsTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Gauges_Should_DescribeEveryOwnedPartition_When_ARecordBlocks()
    {
        // arrange
        using var metrics = new StreamMeter("gauges");
        await using var app = await StreamProcessorHarness.CreateAsync(group: "gauges");
        app.Source.End = 4;
        await app.AssignAsync(0, 1);
        app.Advance(TimeSpan.FromSeconds(15));
        var timestamp = app.Time.GetUtcNow().AddSeconds(-30).ToUnixTimeMilliseconds();
        app.Processor.Receive(0, 0, new FakeRecord(0, 0, []), size: 1, timestamp);
        app.Processor.ReportEnd(1, 4);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();
        await StreamProcessorHarness.WaitUntilAsync(
            () => app.Processor.GetPartitions().Any(p => p.Status.Failure is not null));

        // act
        var measurements = metrics.Observe();

        // assert
        Assert.Equal(
            [
                "messaging.stream.lag {message} fake/orders/gauges/0 = 4",
                "messaging.stream.lag {message} fake/orders/gauges/1 = 0",
                "messaging.stream.oldest_unfinished.age s fake/orders/gauges/0 = 30",
                "messaging.stream.partition.blocked {partition} fake/orders/gauges/0 = 1",
                "messaging.stream.partition.blocked {partition} fake/orders/gauges/1 = 0"
            ],
            measurements);
    }

    [Fact]
    public async Task Gauges_Should_NotReportTheLag_When_TheEndWasNotLookedUp()
    {
        // arrange
        using var metrics = new StreamMeter("no-lookup");
        await using var app = await StreamProcessorHarness.CreateAsync(group: "no-lookup");
        await app.AssignAsync(0);

        // act
        var measurements = metrics.Observe();

        // assert
        Assert.Equal(
            ["messaging.stream.partition.blocked {partition} fake/orders/no-lookup/0 = 0"],
            measurements);
    }

    [Fact]
    public async Task Gauges_Should_NotReportTheLag_When_TheStartIsNotKnownYet()
    {
        // arrange
        using var metrics = new StreamMeter("unconfirmed");
        await using var app = await StreamProcessorHarness.CreateAsync(group: "unconfirmed");
        app.Source.GetCommitted = _ => new TaskCompletionSource<long?>().Task;
        app.Source.End = 4;
        app.Processor.Assign(0, isNew: false);
        app.Advance(TimeSpan.FromSeconds(15));

        // act
        var measurements = metrics.Observe();

        // assert
        Assert.Equal(
            ["messaging.stream.partition.blocked {partition} fake/orders/unconfirmed/0 = 0"],
            measurements);
    }

    [Fact]
    public async Task Gauges_Should_ReportNoLag_When_ThePositionIsPastTheLastLookedUpEnd()
    {
        // arrange
        using var metrics = new StreamMeter("past-the-end");
        await using var app = await StreamProcessorHarness.CreateAsync(group: "past-the-end");
        app.Source.End = 1;
        await app.AssignAsync(0);
        app.Advance(TimeSpan.FromSeconds(15));
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);

        // act
        var measurements = metrics.Observe();

        // assert
        Assert.Equal(
            [
                "messaging.stream.lag {message} fake/orders/past-the-end/0 = 0",
                "messaging.stream.partition.blocked {partition} fake/orders/past-the-end/0 = 0"
            ],
            measurements);
    }

    [Fact]
    public async Task Gauges_Should_LeaveOutAPartition_When_ItWasGivenAway()
    {
        // arrange
        using var metrics = new StreamMeter("given-away");
        await using var app = await StreamProcessorHarness.CreateAsync(group: "given-away");
        await app.AssignAsync(0, 1);

        // act
        app.Processor.Revoke([0], TestToken);
        var afterTheRevoke = metrics.Observe();
        app.Processor.Complete();

        // assert
        Assert.Equal(
            ["messaging.stream.partition.blocked {partition} fake/orders/given-away/1 = 0"],
            afterTheRevoke);
        Assert.Empty(metrics.Observe());
    }

    [Fact]
    public async Task Counters_Should_CountPassedOverAndDeadLetteredRecords()
    {
        // arrange
        using var metrics = new StreamMeter("counters");
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true, group: "counters");
        var confirmed = new TaskCompletionSource();
        app.DeadLetters.Write = _ => confirmed.Task;
        await app.AssignAsync(2);
        app.Receive(2, 0);
        (await app.Gate.NextAsync()).Fail();
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);

        // act
        var beforeTheCopyIsConfirmed = metrics.Counted;
        confirmed.SetResult();
        await app.WaitForPositionAsync(2, 1);
        app.Endpoint.RecordPassedOver(2);

        // assert
        Assert.Empty(beforeTheCopyIsConfirmed);
        Assert.Equal(
            [
                "messaging.stream.dead_lettered.messages {message} fake/orders/counters/2 = 1",
                "messaging.stream.passed_over.messages {message} fake/orders/counters/2 = 1"
            ],
            metrics.Counted);
    }

    [Fact]
    public async Task Gauges_Should_NotReportTheLag_When_ThePartitionStandsStill()
    {
        // arrange
        using var metrics = new StreamMeter("stalled");
        await using var app = await StreamProcessorHarness.CreateAsync(group: "stalled");
        app.Source.Store(0, 50);
        app.Source.Range = (0, 20);
        app.Source.End = 20;
        await app.AssignAsync(0);
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);
        app.Advance(TimeSpan.FromSeconds(15));

        // act
        var measurements = metrics.Observe();

        // assert
        Assert.Equal(["messaging.stream.partition.blocked {partition} fake/orders/stalled/0 = 0"], measurements);
    }

    [Fact]
    public async Task Counters_Should_NotRepeatTheCopy_When_AListenerThrows()
    {
        // arrange
        using var listener = ListenAndThrow("throwing-copy");
        await using var app = await StreamProcessorHarness.CreateAsync(
            deadLetters: true,
            group: "throwing-copy");
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);

        // act
        (await app.Gate.NextAsync()).Fail();
        var next = await app.Gate.NextAsync();

        // assert
        Assert.Equal(1, next.Offset);
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Counters_Should_NotFailAPassedOverRecord_When_AListenerThrows()
    {
        // arrange
        using var listener = ListenAndThrow("throwing-pass");
        await using var bus = await FakeStreamBus.StartAsync(
            t => t.Stream(
                "orders",
                "throwing-pass",
                s =>
                {
                    s.StartFrom = StreamPosition.Earliest;
                    s.ConsumerIdentities.Add(typeof(StreamProcessorHarness.HarnessHandler));
                }),
            b => b.AddEventHandler<StreamProcessorHarness.HarnessHandler>());
        var record = new FakeRecord(0, 0, "{}"u8.ToArray()) { MessageType = "urn:message:unknown" };

        // act
        var handled = await bus.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.False(handled);
        Assert.Equal(1, bus.Endpoint.PassedOver);
    }

    /// <summary>
    /// A listener that fails for every record that is counted for one group.
    /// </summary>
    private static MeterListener ListenAndThrow(string group)
    {
        var listener = new MeterListener
        {
            InstrumentPublished = static (instrument, listener) =>
            {
                if (instrument.Name.StartsWith("messaging.stream.", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>(
            (instrument, _, tags, _) =>
            {
                foreach (var tag in tags)
                {
                    if (!instrument.IsObservable && Equals(tag.Value, group))
                    {
                        throw new InvalidOperationException("The listener is broken.");
                    }
                }
            });
        listener.Start();

        return listener;
    }

    [Fact]
    public async Task Complete_Should_LetTheProcessorBeCollected_When_TheEndpointStops()
    {
        // arrange
        // With options, whose changes the processor follows while it runs.
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: s => s.Configure<StreamOptions>(new ConfigurationBuilder().Build()));
        var processor = await CreateAndCompleteAsync(app);

        // act
        await StreamProcessorHarness.WaitUntilAsync(
            () =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();

                return !processor.TryGetTarget(out _);
            });

        // assert
        Assert.False(processor.TryGetTarget(out _));
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task<WeakReference<StreamProcessor<FakeRecord>>> CreateAndCompleteAsync(
        StreamProcessorHarness app)
    {
        var processor = new StreamProcessor<FakeRecord>(
            app.Endpoint,
            app.Source,
            (record, _, cancellationToken) => app.Gate.ExecuteAsync(record, cancellationToken),
            app.DeadLetters.WriteAsync,
            app.Time,
            app.Endpoint.EndpointLogger);
        processor.Assign(0, isNew: false);
        await processor.GetAssignment(0)!.Start!;
        processor.Tick();
        processor.Complete();

        return new WeakReference<StreamProcessor<FakeRecord>>(processor);
    }

    /// <summary>
    /// The stream metrics of the endpoints of one group.
    /// </summary>
    private sealed class StreamMeter : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<string> _measurements = [];
        private readonly string _group;

        public StreamMeter(string group)
        {
            _group = group;
            _listener.InstrumentPublished = static (instrument, listener) =>
            {
                if (instrument.Name.StartsWith("messaging.stream.", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>(
                (instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.SetMeasurementEventCallback<int>(
                (instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.SetMeasurementEventCallback<double>(
                (instrument, value, tags, _) => Add(instrument, value, tags));
            _listener.Start();
        }

        /// <summary>
        /// What the counters have recorded.
        /// </summary>
        public IReadOnlyList<string> Counted
        {
            get
            {
                lock (_measurements)
                {
                    return _measurements.Order(StringComparer.Ordinal).ToArray();
                }
            }
        }

        /// <summary>
        /// What the gauges report now.
        /// </summary>
        public IReadOnlyList<string> Observe()
        {
            lock (_measurements)
            {
                _measurements.Clear();
            }

            _listener.RecordObservableInstruments();

            return Counted;
        }

        public void Dispose() => _listener.Dispose();

        private void Add<T>(Instrument instrument, T value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            var values = new Dictionary<string, object?>(tags.ToArray());

            if (!Equals(values.GetValueOrDefault("messaging.consumer.group.name"), _group))
            {
                return;
            }

            var measurement = FormattableString.Invariant(
                $"{instrument.Name} {instrument.Unit} {values["messaging.system"]}/")
                + FormattableString.Invariant(
                    $"{values["messaging.destination.name"]}/{_group}/")
                + FormattableString.Invariant(
                    $"{values["messaging.destination.partition.id"]} = {value}");

            lock (_measurements)
            {
                _measurements.Add(measurement);
            }
        }
    }
}
