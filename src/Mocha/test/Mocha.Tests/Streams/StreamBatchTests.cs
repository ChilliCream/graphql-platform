using System.Globalization;

namespace Mocha.Tests.Streams;

public sealed class StreamBatchTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    private static TimeSpan OneSecond => TimeSpan.FromSeconds(1);

    [Fact]
    public async Task Receive_Should_RunAFullBatch_When_MaxBatchSizeRecordsAreBuffered()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 3);
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2, 3);
        await app.WaitForPositionAsync(3);

        // assert
        var call = Assert.Single(app.Calls.All);
        Assert.Equal("items 0,1,2 Size", call.ToString());
        Assert.Equal([0L, 1L, 2L], call.Offsets);
    }

    [Theory]
    [InlineData(typeof(Notice), "notice 2")]
    [InlineData(typeof(Note), "notes 2 Time")]
    public async Task Receive_Should_RunTheBatch_When_AnotherRecordIsBehindIt(Type next, string expected)
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Items(0, 1);

        // act
        app.Receive(next == typeof(Note) ? app.Record<Note>(2) : app.Record<Notice>(2));
        await app.WaitForCallsAsync(1);
        app.Advance(OneSecond);
        await app.WaitForPositionAsync(3);

        // assert
        Assert.Equal(["items 0,1 Forced", expected], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_RunTheBatch_When_ARecordThatNoHandlerTakesIsBehindIt()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Items(0, 1);

        // act
        app.Receive(app.Record<Item>(2) with { MessageType = "urn:message:unknown" });
        await app.WaitForPositionAsync(3);

        // assert
        Assert.Equal(["items 0,1 Forced"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_RunTheBatch_When_TheShareOfThePartitionIsFull()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(bufferSize: 3);
        app.Calls.Hold();
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        var call = await app.Calls.NextAsync();
        var pausedWhileFull = app.Source.Paused.Contains(0);
        call.Gate.SetResult();
        await app.WaitForPositionAsync(3);
        app.Processor.Tick();

        // assert
        Assert.Equal("items 0,1,2 Forced", call.ToString());
        Assert.True(pausedWhileFull);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task Assign_Should_RunAWaitingBatch_When_TheShareShrinksBelowIt()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(bufferSize: 8);
        await app.AssignAsync(0);
        app.Items(0, 1, 2, 3);

        // act
        app.Processor.Assign(1, isNew: false);
        await app.WaitForPositionAsync(4);

        // assert
        Assert.Equal(["items 0,1,2,3 Forced"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task ReportUnreadable_Should_RunAWaitingBatch_When_ThePartitionStaysPausedForItsBuffer()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 10, bufferSize: 10);
        await app.AssignAsync(0);
        app.Items(0, 1, 2, 3, 4, 5);

        // act
        app.Processor.ReportUnreadable(0, new InvalidOperationException("Unreadable."));
        await app.WaitForPositionAsync(6);

        // assert
        Assert.Equal(["items 0,1,2,3,4,5 Forced"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_CountTheTimeoutFromTheFirstRecord_When_MoreArrive()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Items(0);
        app.Advance(TimeSpan.FromMilliseconds(600));
        app.Items(1);

        // act
        app.Advance(TimeSpan.FromMilliseconds(399));
        await Task.Delay(50, TestToken);
        var ranEarly = app.Calls.HasStarted;
        app.Advance(TimeSpan.FromMilliseconds(1));
        await app.WaitForPositionAsync(2);

        // assert
        Assert.False(ranEarly);
        Assert.Equal(["items 0,1 Time"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_NotWaitTheTimeoutAgain_When_TheRecordWaitedForAnEarlierBatch()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 2);
        app.Calls.Hold();
        await app.AssignAsync(0);
        app.Items(0, 1, 2);
        var first = await app.Calls.NextAsync();
        app.Advance(OneSecond);

        // act
        first.Gate.SetResult();
        var second = await app.Calls.NextAsync();

        // assert
        Assert.Equal("items 2 Time", second.ToString());
    }

    [Fact]
    public async Task Receive_Should_TakeNoConcurrency_When_APartitionWaitsForItsBatch()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxConcurrency: 1);
        await app.AssignAsync(0, 1);
        app.ItemsOf(0, 0);

        // act
        app.Notices(1, 0);
        await app.WaitForPositionAsync(1, partition: 1);
        var positionOfTheWaiting = app.Finished(0);
        app.Advance(OneSecond);
        await app.WaitForPositionAsync(1, partition: 0);

        // assert
        Assert.Null(positionOfTheWaiting);
        Assert.Equal(["notice 100", "items 0 Time"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_RunBatchesAtTheSameTime_When_TheyAreOfDifferentPartitions()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 2);
        app.Calls.Hold();
        await app.AssignAsync(0, 1);

        // act
        app.ItemsOf(0, 0);
        app.ItemsOf(1, 0);
        app.ItemsOf(0, 1);
        app.ItemsOf(1, 1);
        var first = await app.Calls.NextAsync();
        var second = await app.Calls.NextAsync();

        // assert
        Assert.Equal(
            ["items 0,1 Size", "items 100,101 Size"],
            new[] { first.ToString(), second.ToString() }.Order(StringComparer.Ordinal));
        Assert.Single(first.Partitions.Distinct());
        Assert.Single(second.Partitions.Distinct());
    }

    [Fact]
    public async Task Receive_Should_KeepTheOrder_When_BatchAndSingleHandlersShareAPartition()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync();
        app.Calls.Hold();
        await app.AssignAsync(0);
        var startedEarly = false;

        // act
        app.Items(0, 1);
        app.Notices(0, 2);
        app.Items(3, 4);
        app.Notices(0, 5);

        for (var i = 0; i < 4; i++)
        {
            var call = await app.Calls.NextAsync();
            await Task.Delay(50, TestToken);
            startedEarly |= app.Calls.HasStarted;
            call.Gate.SetResult();
        }

        await app.WaitForPositionAsync(6);

        // assert
        Assert.False(startedEarly);
        Assert.Equal(
            ["items 0,1 Forced", "notice 2", "items 3,4 Forced", "notice 5"],
            app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_HandleTheWholeBatch_When_ItIsLargerThanEveryDefaultLimit()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 2000);
        await app.AssignAsync(0);

        // act
        app.Items([.. Enumerable.Range(0, 2000).Select(i => (long)i)]);
        await app.WaitForPositionAsync(2000);

        // assert
        var call = Assert.Single(app.Calls.All);
        Assert.Equal(Enumerable.Range(0, 2000), call.Ids);
    }

    [Fact]
    public async Task Receive_Should_BatchTombstones_When_ABatchHandlerTakesThem()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 3);
        await app.AssignAsync(0);

        // act
        app.Receive(app.Tombstone(0));
        app.Receive(app.Tombstone(1));
        app.Receive(app.Tombstone(2));
        await app.WaitForPositionAsync(3);

        // assert
        Assert.Equal(["deleted 0,1,2 Size"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_APartitionWaitsForItsBatch()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(batchTimeout: TimeSpan.FromHours(1));
        app.Source.End = 1;
        await app.AssignAsync(0);
        app.Items(0);

        // act
        for (var i = 0; i < 8; i++)
        {
            app.Advance(TimeSpan.FromSeconds(15));
            await Task.Delay(10, TestToken);
        }

        // assert
        var (_, status) = Assert.Single(app.Processor.GetPartitions());
        Assert.Empty(app.CheckHealth());
        Assert.Null(status.Failure);
        Assert.False(app.Calls.HasStarted);
    }

    [Theory]
    [InlineData("revoked")]
    [InlineData("stopped")]
    public async Task Stop_Should_StartNoBatch_When_APartitionIsGivenUpWhileItWaits(string ending)
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Items(0, 1);

        // act
        if (ending == "revoked")
        {
            app.Processor.Revoke([0], TestToken);
        }
        else
        {
            app.Processor.Stop();
        }

        app.Advance(OneSecond);
        await Task.Delay(50, TestToken);
        app.Processor.Complete();

        // assert
        Assert.False(app.Calls.HasStarted);
        Assert.Equal(0, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Stop_Should_StartNoBatch_When_ItsRecordsAreStillCollected()
    {
        // arrange
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: ReceiveHooks.Register(
                before: async context =>
                {
                    if (context.MessageId == "orders/0/1")
                    {
                        reached.SetResult();
                        await gate.Task;
                    }
                }));
        await app.AssignAsync(0);
        app.Items(0, 1, 2);
        await reached.Task.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // act
        app.Processor.Stop();
        gate.SetResult();
        await StreamProcessorHarness.WaitUntilAsync(() => !app.Processor.IsDraining);

        // assert
        Assert.False(app.Calls.HasStarted);
        Assert.Null(app.Finished());
    }

    [Fact]
    public async Task Stop_Should_LetTheBatchEnd_When_ItRuns()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 3);
        app.Calls.Hold();
        await app.AssignAsync(0);
        app.Items(0, 1, 2);
        var call = await app.Calls.NextAsync();

        // act
        app.Processor.Stop();
        var draining = app.Processor.IsDraining;
        call.Gate.SetResult();
        await StreamProcessorHarness.WaitUntilAsync(() => !app.Processor.IsDraining);
        app.Processor.Complete();

        // assert
        Assert.True(draining);
        Assert.Equal(3, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Complete_Should_FinishNoRecord_When_TheBatchReturnsBecauseItWasCancelled()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(maxBatchSize: 3);
        app.Calls.Handle = static async call => await Task
            .Delay(Timeout.Infinite, call.CancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await app.AssignAsync(0);
        app.Items(0, 1, 2);
        await app.Calls.NextAsync();
        var assignment = app.Processor.GetAssignment(0)!;

        // act
        app.Processor.Complete();
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Null(assignment.Finished);
        Assert.Equal(0, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Receive_Should_LeaveOutTheExpiredAndEndAtTheUnreadable_When_TheyAreInABatch()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: b => b.AddResilience(p => p.On<UnreadableMessageException>().DeadLetter()));
        await app.AssignAsync(0);

        // act
        app.Items(0);
        app.Receive(app.Record<Item>(1) with { DeliverBy = DateTimeOffset.UnixEpoch });
        app.Items(2);
        app.Receive(app.Record<Item>(3) with { Body = "not json"u8.ToArray() });
        app.Items(4);
        await app.WaitForPositionAsync(4);
        app.Advance(OneSecond);
        await app.WaitForPositionAsync(5);

        // assert
        var (record, failure) = Assert.Single(app.DeadLetters.Written);
        Assert.Equal(["items 0,2 Forced", "items 4 Time"], app.Calls.Descriptions);
        Assert.Equal(3, record.Offset);
        Assert.IsType<UnreadableMessageException>(failure);
    }

    [Theory]
    [InlineData(typeof(Notice), "notice 1")]
    [InlineData(typeof(Note), "notes 1 Forced")]
    public async Task Receive_Should_RunTheBatchFirst_When_AMiddlewareSendsARecordToAnotherHandler(
        Type changed,
        string expected)
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: ReceiveHooks.ChangeType("orders/0/1", changed));
        app.Calls.Hold();
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        var first = await app.Calls.NextAsync();
        await Task.Delay(50, TestToken);
        var startedEarly = app.Calls.HasStarted;
        first.Gate.SetResult();
        (await app.Calls.NextAsync()).Gate.SetResult();
        await app.WaitForPositionAsync(2);
        app.Advance(OneSecond);
        (await app.Calls.NextAsync()).Gate.SetResult();
        await app.WaitForPositionAsync(3);

        // assert
        Assert.False(startedEarly);
        Assert.Equal(["items 0 Forced", expected, "items 2 Time"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_HoldTheOtherHandlerBack_When_TheBatchInFrontOfItFails()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: ReceiveHooks.ChangeType("orders/0/2", typeof(Notice)));
        app.Calls.Handle = static call => call.Ids.Length > 1
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await app.WaitForPositionAsync(3);

        // assert
        Assert.Equal(
            ["items 0,1 Forced", "items 0 Forced", "items 1 Forced", "notice 2"],
            app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_RunABatchOfOne_When_AMiddlewareSendsARecordToABatchHandler()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: ReceiveHooks.ChangeType("orders/0/0", typeof(Item)));
        await app.AssignAsync(0);

        // act
        app.Notices(0, 0);
        await app.WaitForPositionAsync(1);

        // assert
        Assert.Equal(["items 0 Forced"], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Receive_Should_RunTheBatchFirst_When_ARecordFailsBeforeItReachesTheHandler()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: ReceiveHooks.Register(
                before: context => context.MessageId == "orders/0/2"
                    ? throw new InvalidOperationException("Failed by the test.")
                    : default),
            configureServices: logs.Register);
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await StreamProcessorHarness.WaitUntilAsync(() => logs.Errors.Count > 0);

        // assert
        var assignment = app.Processor.GetAssignment(0)!;
        Assert.Equal(["items 0,1 Forced"], app.Calls.Descriptions);
        Assert.Equal(2, assignment.Finished);
        Assert.Equal("Failed by the test.", assignment.Failure?.Message);
    }

    [Fact]
    public async Task Receive_Should_RunTheRestAgain_When_APipelineFailsAfterItsBatch()
    {
        // arrange
        var logs = new LogRecorder();
        var failures = 0;
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: ReceiveHooks.Register(
                after: context => context.MessageId == "orders/0/2" && ++failures == 1
                    ? throw new InvalidOperationException("Failed by the test.")
                    : default),
            configureServices: logs.Register);
        app.Calls.Hold();
        await app.AssignAsync(0);
        app.Items(0, 1, 2, 3, 4);

        // act
        (await app.Calls.NextAsync()).Gate.SetResult();
        var alone = await app.Calls.NextAsync();
        var positionWhileItRunsAgain = app.Finished();
        alone.Gate.SetResult();
        (await app.Calls.NextAsync()).Gate.SetResult();
        (await app.Calls.NextAsync()).Gate.SetResult();
        await app.WaitForPositionAsync(5);

        // assert
        Assert.Equal(2, positionWhileItRunsAgain);
        Assert.Equal(
            ["items 0,1,2,3,4 Size", "items 2 Forced", "items 3 Forced", "items 4 Forced"],
            app.Calls.Descriptions);
        Assert.Equal(
            [
                "The record of 'orders' partition 0 at offset 2 failed for the group 'billing' after its "
                    + "batch was handled. It runs again on its own."
            ],
            logs.Warnings);
        Assert.Empty(logs.Errors);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Fail_Should_BlockOnlyTheBadRecord_When_ABatchFails(int bad)
    {
        // arrange
        var logs = new LogRecorder();
        var broken = true;
        await using var app = await StreamBatchHarness.CreateAsync(configureServices: logs.Register);
        app.Calls.Handle = call => broken && call.Ids.Contains(bad)
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2, 3, 4);
        await StreamProcessorHarness.WaitUntilAsync(() => logs.Errors.Count > 0);
        var positionWhileBlocked = app.Finished();
        var failureWhileBlocked = app.Processor.GetAssignment(0)!.Failure;
        broken = false;
        app.Advance(OneSecond);
        await app.WaitForPositionAsync(5);

        // assert
        var alone = Enumerable.Range(0, 5).SelectMany(
            id => Enumerable.Repeat($"items {id} Forced", id == bad ? 2 : 1));
        Assert.Equal(bad == 0 ? null : bad, positionWhileBlocked);
        Assert.Equal(
            "Failed by the test.",
            Assert.IsType<InvalidOperationException>(failureWhileBlocked).Message);
        Assert.Equal(["items 0,1,2,3,4 Size", .. alone], app.Calls.Descriptions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Fail_Should_DeadLetterOnlyTheBadRecord_When_ABatchFails(int bad)
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(deadLetters: true);
        app.Calls.Handle = call => call.Ids.Contains(bad)
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2, 3, 4);
        await app.WaitForPositionAsync(5);
        app.Items(5, 6, 7, 8, 9);
        await app.WaitForPositionAsync(10);

        // assert
        var alone = Enumerable.Range(0, 5).Select(id => $"items {id} Forced");
        Assert.Equal(bad, Assert.Single(app.DeadLetters.Written).Record.Offset);
        Assert.Equal(
            ["items 0,1,2,3,4 Size", .. alone, "items 5,6,7,8,9 Size"],
            app.Calls.Descriptions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Fail_Should_DiscardOnlyTheBadRecord_When_ABatchFails(int bad)
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            configureBus: b => b.AddResilience(p => p.On<InvalidOperationException>().Discard()));
        app.Calls.Handle = call => call.Ids.Contains(bad)
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2, 3, 4);
        await app.WaitForPositionAsync(5);

        // assert
        var alone = Enumerable.Range(0, 5).Select(id => $"items {id} Forced");
        Assert.Empty(app.DeadLetters.Written);
        Assert.Equal(["items 0,1,2,3,4 Size", .. alone], app.Calls.Descriptions);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(4)]
    public async Task Release_Should_ReleaseOnlyTheBadRecord_When_ABatchFails(int bad)
    {
        // arrange
        var logs = new LogRecorder();
        var settings = new StreamDeadLetterTests.ReleaseSettings();
        await using var app = await StreamBatchHarness.CreateAsync(
            configureServices: services =>
            {
                logs.Register(services);
                settings.Register(services);
            });
        app.Calls.Handle = call => call.Ids.Contains(bad)
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);
        app.Items(0, 1, 2, 3, 4);
        await StreamProcessorHarness.WaitUntilAsync(() => logs.Errors.Count > 0);

        // act
        settings.Release(partition: "0", offset: bad.ToString(CultureInfo.InvariantCulture));
        await app.WaitForPositionAsync(5);

        // assert
        var alone = Enumerable.Range(0, 5).Select(id => $"items {id} Forced");
        Assert.Equal(bad, Assert.Single(app.DeadLetters.Written).Record.Offset);
        Assert.Equal(["items 0,1,2,3,4 Size", .. alone], app.Calls.Descriptions);
    }

    [Fact]
    public async Task Fail_Should_LogOneWarning_When_ABatchIsSplit()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureServices: logs.Register);
        app.Calls.Handle = static call => call.Ids.Length > 1
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await app.WaitForPositionAsync(3);

        // assert
        Assert.Equal(
            [
                "A batch of 'orders' partition 0 failed for the group 'billing', from offset 0 to 2. Its "
                    + "records run again one at a time."
            ],
            logs.Warnings);
        Assert.Empty(logs.Errors);
    }

    [Fact]
    public async Task Fail_Should_MatchThePolicyWithTheExceptionOfTheHandler_When_ABatchFails()
    {
        // arrange
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 3,
            configureBus: b => b.AddResilience(
                p => p.On<TimeoutException>().Retry(2, TimeSpan.Zero).ThenDeadLetter()));
        app.Calls.Handle = static call => call.Ids.Contains(1) ? throw new TimeoutException() : default;
        await app.AssignAsync(0);

        // act
        app.Items(0, 1, 2);
        await app.WaitForPositionAsync(3);

        // assert
        var (record, failure) = Assert.Single(app.DeadLetters.Written);
        Assert.Equal(1, record.Offset);
        Assert.IsType<TimeoutException>(failure);
        Assert.Equal(
            [
                "items 0,1,2 Size",
                "items 0,1,2 Size",
                "items 0,1,2 Size",
                "items 0 Forced",
                "items 1 Forced",
                "items 1 Forced",
                "items 1 Forced",
                "items 2 Forced"
            ],
            app.Calls.Descriptions);
    }

    [Fact]
    public async Task Fail_Should_NotCountForTheBrake_When_ABatchFails()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 4,
            deadLetters: true,
            configureServices: logs.Register);
        app.Calls.Handle = static _ => throw new InvalidOperationException("Failed by the test.");
        await app.AssignAsync(0);

        // act
        app.Items([.. Enumerable.Range(0, 12).Select(i => (long)i)]);
        await StreamProcessorHarness.WaitUntilAsync(
            () => logs.Errors.Any(e => e.Contains("is blocked", StringComparison.Ordinal)));

        // assert
        Assert.Equal(
            Enumerable.Range(0, 10).Select(i => (long)i),
            app.DeadLetters.Written.Select(w => w.Record.Offset));
        Assert.Equal(10, app.Finished());
    }

    [Fact]
    public async Task Succeed_Should_ReleaseTheBrake_When_ABatchWasHandled()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamBatchHarness.CreateAsync(
            maxBatchSize: 2,
            deadLetters: true,
            configureServices: logs.Register);
        app.Calls.Handle = static call => call.Partitions[0] == 0
            ? throw new InvalidOperationException("Failed by the test.")
            : default;
        await app.AssignAsync(0, 1);
        app.Items([.. Enumerable.Range(0, 12).Select(i => (long)i)]);
        await StreamProcessorHarness.WaitUntilAsync(
            () => logs.Errors.Any(e => e.Contains("is blocked", StringComparison.Ordinal)));

        // act
        app.ItemsOf(1, 0, 1);
        await app.WaitForPositionAsync(2, partition: 1);
        app.Advance(OneSecond);
        await app.WaitForPositionAsync(12);

        // assert
        Assert.Equal(12, app.DeadLetters.Written.Count);
    }
}
