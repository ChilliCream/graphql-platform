using System.Collections.Concurrent;
using System.Diagnostics;

namespace Mocha.Tests.Streams;

/// <summary>
/// Batches whose records run through receive middleware that holds, repeats or fails them.
/// </summary>
public sealed class StreamBatchPipelineTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private static TimeSpan ArrivalLimit => TimeSpan.FromSeconds(5);

    [Fact]
    public async Task Receive_Should_RunTheBatchAtTheLimit_When_AMiddlewareHoldsALaterRecord()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: ReceiveHooks.LimitConcurrency(2),
            configureServices: logs.Register);
        await app.AssignAsync(0);
        app.Items(0, 1, 2, 3, 4);
        await app.WaitForTimerAsync(ArrivalLimit);

        // act
        app.Advance(ArrivalLimit);
        await app.WaitForPositionAsync(5);

        // assert
        Assert.Equal(
            ["items 0,1 Forced", "items 2 Forced", "items 3,4 Time"],
            app.Calls.Descriptions);
        Assert.Equal(
            [
                "The record of 'orders' partition 0 at offset 2 did not reach the batch handler in "
                    + "time for the group 'billing'. The batch runs without it. Records in the "
                    + "batch: 2."
            ],
            logs.Warnings);
    }

    [Fact]
    public async Task Receive_Should_HandleEachRecordOnce_When_AHeldRecordFollowsAFailedBatch()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: ReceiveHooks.LimitConcurrency(2));
        app.Calls.Handle = static call => call.Ids.Length > 1
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);
        app.Items(0, 1, 2);
        app.Advance(TimeSpan.FromSeconds(1));
        await app.WaitForTimerAsync(ArrivalLimit);

        // act
        app.Advance(ArrivalLimit);
        await app.WaitForPositionAsync(3);

        // assert
        Assert.Equal(
            ["items 0,1 Forced", "items 0 Forced", "items 1 Forced", "items 2 Forced"],
            app.Calls.Descriptions);
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("stopped")]
    [InlineData("lost")]
    public async Task Stop_Should_EndTheWaitAtOnce_When_AMiddlewareHoldsALaterRecord(string ending)
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: ReceiveHooks.LimitConcurrency(2));
        await app.AssignAsync(0);
        app.Items(0, 1, 2, 3, 4);
        await app.WaitForTimerAsync(ArrivalLimit);
        var assignment = app.Processor.GetAssignment(0)!;

        // act
        var givenUp = Task.Run(
            () =>
            {
                switch (ending)
                {
                    case "revoked":
                        app.Processor.Revoke([0], TestToken);
                        break;

                    case "lost":
                        app.Processor.Lose([0]);
                        break;

                    default:
                        app.Processor.Stop();
                        break;
                }
            },
            TestToken);
        await givenUp.WaitAsync(StreamProcessorHarness.Timeout, TestToken);
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);
        app.Processor.Complete();

        // assert
        Assert.False(app.Calls.HasStarted);
        Assert.Equal(0, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Receive_Should_HandleTheRecordsInOrder_When_TheyArriveAsTheLimitEnds()
    {
        // arrange
        var handled = new List<string>();

        // act
        for (var attempt = 0; attempt < 100; attempt++)
        {
            var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var app = await StreamBatchHarness.CreateAsync(
                maxBatchSize: 3,
                configureBus: ReceiveHooks.Register(
                    before: async context =>
                    {
                        if (context.MessageId == "orders/0/1")
                        {
                            await gate.Task;
                        }
                    }));
            await app.AssignAsync(0);
            app.Items(0, 1, 2);
            await app.WaitForTimerAsync(ArrivalLimit);
            gate.SetResult();
            Thread.SpinWait(attempt * 20);
            app.Advance(ArrivalLimit);
            await app.WaitForPositionAsync(3);
            handled.Add(string.Join(',', app.Calls.All.SelectMany(c => c.Ids)));
        }

        // assert
        Assert.Equal(Enumerable.Repeat("0,1,2", 100), handled);
    }

    [Fact]
    public async Task Fail_Should_ReachNoHandlerAgain_When_AMiddlewareRepeatsTheSplitRecords()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: ReceiveHooks.RetryOnce(),
            configureServices: logs.Register);
        app.Calls.Handle = static call => call.Ids.Contains(0)
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await StreamProcessorHarness.WaitUntilAsync(() => logs.Errors.Count > 0);

        // assert
        Assert.Equal(
            ["items 0,1,2 Size", "items 0 Forced", "items 0 Forced"],
            app.Calls.Descriptions);
        Assert.Null(app.Finished());
    }

    [Fact]
    public async Task Fail_Should_KeepTheOtherHandlerBack_When_AMiddlewareRepeatsTheRecords()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: builder =>
            {
                ReceiveHooks.ChangeType("orders/0/2", typeof(Notice))(builder);
                ReceiveHooks.RetryOnce("orders/0/2")(builder);
            },
            configureServices: logs.Register);
        app.Calls.Handle = static call => call.Ids.Contains(0)
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await StreamProcessorHarness.WaitUntilAsync(() => logs.Errors.Count > 0);

        // assert
        Assert.Equal(["items 0,1 Forced", "items 0 Forced"], app.Calls.Descriptions);
        Assert.Null(app.Finished());
    }

    [Fact]
    public async Task Fail_Should_KeepTheRecordsBehindBack_When_TheyFailOnTheWayBackAndAreRepeated()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: ReceiveHooks.Around(
                static async (context, next) =>
                {
                    async ValueTask FailAfterAsync()
                    {
                        await next(context);
                        throw new InvalidOperationException("Failed by the test.");
                    }

                    try
                    {
                        await FailAfterAsync();
                    }
                    catch (InvalidOperationException)
                    {
                        await FailAfterAsync();
                    }
                }),
            configureServices: logs.Register);
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await StreamProcessorHarness.WaitUntilAsync(() => logs.Errors.Count > 0);

        // assert
        Assert.Equal(
            ["items 0,1,2 Size", "items 0 Forced", "items 0 Forced", "items 0 Forced"],
            app.Calls.Descriptions);
        Assert.Null(app.Finished());
    }

    [Fact]
    public async Task Fail_Should_HandleEachRecordTwice_When_AMiddlewareAlwaysFailsAfterTheHandler()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 20,
            configureBus: builder =>
            {
                builder.AddResilience(p => p.On<InvalidOperationException>().DeadLetter());
                ReceiveHooks.Register(
                    after: static _ => throw new InvalidOperationException("Failed by the test."))(
                    builder);
            });
        await app.AssignAsync(0);

        // act
        app.Items([.. Enumerable.Range(0, 20).Select(i => (long)i)]);
        await StreamProcessorHarness.WaitUntilAsync(
            () =>
            {
                app.Advance(TimeSpan.FromSeconds(1));
                return app.Finished() == 20;
            });

        // assert
        Assert.Equal(40, app.Calls.All.Sum(c => c.Ids.Length));
        Assert.Equal(20, app.DeadLetters.Written.Count);
    }

    [Fact]
    public async Task Fail_Should_HandleTheOthersOneByOne_When_ARecordOfTheFailedBatchHasExpired()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync();
        app.Calls.Handle = static call => call.Ids.Length > 1
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0);
        app.Receive(app.Record<Item>(1) with { DeliverBy = DateTimeOffset.UnixEpoch });
        app.Items(2);
        app.Receive(app.Record<Item>(3) with { DeliverBy = DateTimeOffset.UnixEpoch });
        app.Items(4);
        await app.WaitForPositionAsync(5);

        // assert
        Assert.Equal(
            ["items 0,2,4 Size", "items 0 Forced", "items 2 Forced", "items 4 Forced"],
            app.Calls.Descriptions);
        Assert.Equal(0, app.Processor.GetAssignment(0)!.BufferedBytes);
    }

    [Fact]
    public async Task Fail_Should_MarkOnlyTheBatchAsFailed_When_ABatchIsSplit()
    {
        // arrange
        using var trace = new Activity("test").Start();
        var spans = new ConcurrentQueue<Activity>();
        using var listener = Record(trace.TraceId, spans);
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 100,
            configureBus: builder =>
            {
                builder.AddInstrumentation();
                ReceiveHooks.TraceAs(trace)(builder);
            });
        app.Calls.Handle = static call => call.Ids.Length > 1
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items([.. Enumerable.Range(0, 100).Select(i => (long)i)]);
        await app.WaitForPositionAsync(100);

        // assert
        var receives = spans.Where(s => s.OperationName.StartsWith("receive ")).ToArray();
        var failed = Assert.Single(spans, s => s.Status == ActivityStatusCode.Error);
        var recorded = spans
            .SelectMany(s => s.Events)
            .SelectMany(e => e.Tags)
            .Sum(t => t.Value?.ToString()?.Length ?? 0);
        Assert.Equal(200, receives.Length);
        Assert.Equal(100, failed.GetTagItem("messaging.batch.message_count"));
        Assert.InRange(recorded, 1, 20_000);
    }

    // Records the spans of one trace and those that link to it, so that the tests that run at the
    // same time are not traced.
    private static ActivityListener Record(ActivityTraceId traceId, ConcurrentQueue<Activity> spans)
    {
        bool IsLinked(IEnumerable<ActivityLink>? links)
            => links?.Any(l => l.Context.TraceId == traceId) == true;

        var listener = new ActivityListener
        {
            ShouldListenTo = static _ => true,
            Sample = (ref ActivityCreationOptions<ActivityContext> options)
                => options.Parent.TraceId == traceId || IsLinked(options.Links)
                    ? ActivitySamplingResult.AllDataAndRecorded
                    : ActivitySamplingResult.None,
            ActivityStopped = activity =>
            {
                if (activity.TraceId == traceId || IsLinked(activity.Links))
                {
                    spans.Enqueue(activity);
                }
            }
        };
        ActivitySource.AddActivityListener(listener);

        return listener;
    }
}
