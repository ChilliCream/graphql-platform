using System.Collections.Concurrent;

namespace Mocha.Tests.Streams;

public sealed class StreamProcessorTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Receive_Should_RunOneRecordAfterAnother_When_RecordsShareAPartition()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);

        // act
        app.Receive(0, 0, 1, 2);
        var first = await app.Gate.NextAsync();
        var startedWhileFirstRuns = app.Gate.HasStarted;
        first.Succeed();
        var second = await app.Gate.NextAsync();
        second.Succeed();
        var third = await app.Gate.NextAsync();
        third.Succeed();

        // assert
        Assert.False(startedWhileFirstRuns);
        Assert.Equal([0L, 1L, 2L], [first.Offset, second.Offset, third.Offset]);
    }

    [Fact]
    public async Task Receive_Should_NotAskForTheType_When_TheEndpointHasNoBatchHandler()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);

        // act
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();

        // assert
        Assert.Equal(0, app.Endpoint.ResolvedRecords);
    }

    [Fact]
    public async Task Receive_Should_HandleAsManyPartitionsAsConfigured_When_MorePartitionsHaveRecords()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(maxConcurrency: 2);
        await app.AssignAsync(0, 1, 2);

        // act
        app.Receive(0, 0);
        app.Receive(1, 0);
        app.Receive(2, 0);
        var first = await app.Gate.NextAsync();
        var second = await app.Gate.NextAsync();
        await Task.Delay(50, TestToken);
        var thirdStartedEarly = app.Gate.HasStarted;
        first.Succeed();
        var third = await app.Gate.NextAsync();
        second.Succeed();
        third.Succeed();

        // assert
        Assert.False(thirdStartedEarly);
        Assert.Equal([0, 1, 2], new[] { first.Partition, second.Partition, third.Partition }.Order());
    }

    [Fact]
    public async Task Commit_Should_StopAtRunningRecord_When_IntervalPasses()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        var running = await app.Gate.NextAsync();

        // act
        app.CommitInterval();

        // assert
        Assert.Equal(1, app.Source.CommittedOffset(0));
        Assert.False(running.Completion.IsCompleted);
        running.Succeed();
    }

    [Fact]
    public async Task Commit_Should_StopAtBlockedRecord_When_IntervalPasses()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1, 2);
        (await app.Gate.NextAsync()).Succeed();
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // act
        app.CommitInterval();

        // assert
        Assert.Equal(1, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Commit_Should_HappenEveryFiveSeconds_When_PositionMoves()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);

        // act
        app.Time.Advance(TimeSpan.FromSeconds(4.999));
        app.Processor.Tick();
        var early = app.Source.CommittedOffset(0);
        app.Time.Advance(TimeSpan.FromMilliseconds(1));
        app.Processor.Tick();

        // assert
        Assert.Equal(0, early);
        Assert.Equal(1, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Commit_Should_BeTriedAgain_When_ItFailed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.Source.Commit = static _ => Task.FromException(new TimeoutException());

        // act
        app.CommitInterval();
        app.Processor.Tick();
        var failures = app.Processor.CommitFailures;
        app.Source.Commit = null;
        app.CommitInterval();
        app.Processor.Tick();

        // assert
        Assert.Equal(1, failures);
        Assert.Equal(1, app.Source.CommittedOffset(0));
        Assert.Equal(0, app.Processor.CommitFailures);
    }

    [Fact]
    public async Task Revoke_Should_CommitTheRunningRecord_When_ItEndsInTime()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        var running = await app.Gate.NextAsync();

        // act
        var revoke = Task.Run(() => app.Processor.Revoke([0], TestToken), TestToken);
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(20));
        var endedEarly = revoke.IsCompleted;
        running.Succeed();
        await revoke.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.False(endedEarly);
        Assert.False(app.Gate.HasStarted);
        Assert.Equal(1, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Revoke_Should_NotCountTheRecord_When_CancelledHandlerReturns()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        var running = await app.Gate.NextAsync();
        var assignment = app.Processor.GetAssignment(0)!;

        // A handler that honors its token and returns without doing its work.
        await using var registration = running.CancellationToken.Register(running.Succeed);

        // act
        var revoke = Task.Run(() => app.Processor.Revoke([0], TestToken), TestToken);
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(20));
        app.Time.Advance(TimeSpan.FromSeconds(20));
        await revoke.WaitAsync(StreamProcessorHarness.Timeout, TestToken);
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Equal(1, assignment.Finished);
        Assert.Equal(1, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Revoke_Should_NotWaitForThePause_When_RecordIsBlocked()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // act
        app.Processor.Revoke([0], TestToken);

        // assert
        Assert.Equal(0, app.Source.CommittedOffset(0));
        Assert.Null(app.Processor.GetAssignment(0));
    }

    [Fact]
    public async Task Revoke_Should_NotStartThePartition_When_ItsStartWasPending()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Processor.Assign(0, isNew: false);
        await app.Processor.GetAssignment(0)!.Start!
            .WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // act
        app.Processor.Revoke([0], TestToken);
        app.Processor.Tick();

        // assert
        Assert.Empty(app.Source.Started);
        Assert.False(app.Processor.HasPending);
    }

    [Fact]
    public async Task Revoke_Should_EndTheWait_When_TheTokenIsCancelled()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        using var abort = new CancellationTokenSource();

        // act
        var revoke = Task.Run(() => app.Processor.Revoke([0], abort.Token), TestToken);
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(20));
        await abort.CancelAsync();
        await revoke.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.True(running.CancellationToken.IsCancellationRequested);
        Assert.Equal(0, app.Source.CommittedOffset(0));
        running.Succeed();
    }

    [Fact]
    public async Task Lose_Should_CancelTheHandlerAndCommitNothing_When_PartitionIsGone()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        var running = await app.Gate.NextAsync();

        // act
        app.Processor.Lose([0]);

        // assert
        Assert.True(running.CancellationToken.IsCancellationRequested);
        Assert.Equal(0, app.Source.CommittedOffset(0));
        running.Succeed();
    }

    [Fact]
    public async Task Succeed_Should_HaveNoEffect_When_TheAssignmentHasEnded()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var late = await app.Gate.NextAsync();
        var old = app.Processor.GetAssignment(0)!;
        app.Processor.Lose([0]);
        app.Processor.Assign(0, isNew: false);

        // act
        late.Succeed();
        await old.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);
        await app.StartAsync(0);
        app.CommitInterval();

        // assert
        Assert.Null(old.Finished);
        Assert.Null(app.Processor.GetAssignment(0)!.Finished);
        Assert.Equal(0, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Assign_Should_WaitForTheRunningHandler_When_PartitionComesBackTwice()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        app.Processor.Lose([0]);
        app.Processor.Assign(0, isNew: false);
        app.Processor.Lose([0]);

        // act
        app.Processor.Assign(0, isNew: false);
        var start = app.Processor.GetAssignment(0)!.Start!;

        // The lookup waits for the handler once it has started the clock of that wait.
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(20));
        var startedEarly = start.IsCompleted;
        running.Succeed();
        await app.StartAsync(0);
        app.Receive(0, 0);
        var again = await app.Gate.NextAsync();

        // assert
        Assert.False(startedEarly);
        Assert.Equal(0, again.Offset);
        again.Succeed();
    }

    [Fact]
    public async Task Assign_Should_StoreNoPosition_When_PartitionIsGoneBeforeTheLookupEnds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var committed = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Source.GetCommitted = _ => committed.Task;
        app.Processor.Assign(0, isNew: false);
        var start = app.Processor.GetAssignment(0)!.Start!;

        // act
        app.Processor.Lose([0]);
        committed.SetResult(null);

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => start.WaitAsync(StreamProcessorHarness.Timeout, TestToken));
        Assert.Empty(app.Source.Commits);
    }

    [Fact]
    public async Task Assign_Should_StoreTheStartPosition_Before_TheFirstRecordIsRead()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(startFrom: StreamPosition.Latest);
        var commit = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Source.StartOffset = 42;
        app.Source.Commit = _ => commit.Task;
        app.Processor.Assign(0, isNew: false);
        app.Processor.Tick();

        // act
        app.Receive(0, 42);
        var startedBeforeCommit = app.Source.Started.Count;
        commit.SetResult();
        await app.StartAsync(0);

        // assert
        Assert.Equal(0, startedBeforeCommit);
        Assert.False(app.Gate.HasStarted);
        Assert.Equal(42, app.Source.CommittedOffset(0));
        Assert.Equal([(0, 42L)], app.Source.Started);
    }

    [Fact]
    public async Task Assign_Should_ReadFromTheFirstRecord_When_PartitionIsNew()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(startFrom: StreamPosition.Latest);

        // act
        app.Processor.Assign(3, isNew: true);
        await app.StartAsync(3);

        // assert
        Assert.Same(StreamPosition.Earliest, Assert.Single(app.Source.Resolved));
    }

    [Fact]
    public async Task Assign_Should_LookUpAgain_When_TheStoredPositionCannotBeRead()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var attempts = 0;
        app.Source.GetCommitted = _ => Interlocked.Increment(ref attempts) == 1
            ? Task.FromException<long?>(new TimeoutException())
            : Task.FromResult<long?>(7);
        app.Processor.Assign(0, isNew: false);

        // act
        var pause = await app.Time.NextTimerAsync();
        app.Time.Advance(pause);
        await app.StartAsync(0);

        // assert
        Assert.Equal(TimeSpan.FromSeconds(1), pause);
        Assert.Empty(app.Source.Resolved);
        Assert.True(app.Processor.GetAssignment(0)!.IsConfirmed);
    }

    [Fact]
    public async Task Assign_Should_ResolveTheStartOnce_When_StoringItFails()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(startFrom: StreamPosition.Latest);
        var attempts = 0;
        app.Source.StartOffset = 3;
        app.Source.Commit = _ => Interlocked.Increment(ref attempts) == 1
            ? Task.FromException(new TimeoutException())
            : Task.CompletedTask;
        app.Processor.Assign(0, isNew: false);

        // act
        app.Time.Advance(await app.Time.NextTimerAsync());
        await app.StartAsync(0);

        // assert
        Assert.Single(app.Source.Resolved);
        Assert.Equal(3, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Receive_Should_PauseOnlyTheFullPartition_When_ItsBufferIsFull()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 8);
        await app.AssignAsync(0, 1);

        // act
        app.Receive(1, 0);
        app.Receive(0, 0, 1, 2, 3);
        int[] pausedWhenFull = [.. app.Source.Paused];
        var first = await NextOfAsync(app, 0);
        first.Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.Processor.Tick();
        int[] pausedAboveHalf = [.. app.Source.Paused];
        (await NextOfAsync(app, 0)).Succeed();
        await app.WaitForPositionAsync(0, 2);
        app.Processor.Tick();

        // assert
        Assert.Equal([0], pausedWhenFull);
        Assert.Equal([0], pausedAboveHalf);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task Receive_Should_ResumeTheFullPartition_When_TheBlockedRecordSucceeds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 2);
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Fail();
        var pause = await app.Time.NextTimerAsync();

        // act
        app.Processor.Tick();
        var pausedWhileBlocked = app.Source.Paused.Contains(0);
        app.Time.Advance(pause);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.Processor.Tick();

        // assert
        Assert.True(pausedWhileBlocked);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task Run_Should_DoubleThePauseUpTo30Seconds_When_RecordKeepsFailing()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var pauses = new List<double>();
        var ranEarly = 0;

        // act
        for (var i = 0; i < 7; i++)
        {
            (await app.Gate.NextAsync()).Fail();
            var pause = await app.Time.NextTimerAsync();
            pauses.Add(pause.TotalSeconds);
            app.Time.Advance(pause - TimeSpan.FromMilliseconds(1));
            ranEarly += app.Gate.HasStarted ? 1 : 0;
            app.Time.Advance(TimeSpan.FromMilliseconds(1));
        }

        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Equal([1, 2, 4, 8, 16, 30, 30], pauses);
        Assert.Equal(0, ranEarly);
        Assert.Null(app.Processor.GetAssignment(0)!.BlockedSince);
    }

    [Fact]
    public async Task Run_Should_HandleOtherPartitions_When_ABlockedRecordPauses()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(maxConcurrency: 1);
        await app.AssignAsync(0, 1);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // act
        app.Receive(1, 0);
        var other = await app.Gate.NextAsync();

        // assert
        Assert.Equal(1, other.Partition);
        other.Succeed();
    }

    [Fact]
    public async Task ReportNoPosition_Should_ContinueAtTheFirstRecord_When_RecordsWereDeleted()
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: log.Register);
        app.Source.Store(0, 5);
        app.Source.Range = (10, 20);
        await app.AssignAsync(0);

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // assert
        Assert.Equal([(0, 10L)], app.Source.Started);
        Assert.Empty(app.Source.Paused);
        Assert.Equal(
            ["Records of 'orders' partition 0 were deleted before the group 'billing' read them. "
                + "Reading continues at offset 10 instead of 5, which skips 5 records."],
            log.Errors);
    }

    [Fact]
    public async Task ReportNoPosition_Should_LeaveThePartition_When_PositionIsBeyondTheEnd()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 50);
        app.Source.Range = (0, 20);
        await app.AssignAsync(0);

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);
        app.Receive(0, 50);
        app.CommitInterval();

        // assert
        Assert.True(app.Processor.GetAssignment(0)!.IsStalled);
        Assert.Equal([0], app.Source.Paused);
        Assert.Equal(0, app.Processor.GetAssignment(0)!.BufferedBytes);
        Assert.Empty(app.Source.Commits);
    }

    [Fact]
    public async Task Stop_Should_DrainTheRunningRecord_When_TheEndpointStops()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        var running = await app.Gate.NextAsync();

        // act
        app.Processor.Stop();
        var drainingWhileRunning = app.Processor.IsDraining;
        running.Succeed();
        await StreamProcessorHarness.WaitUntilAsync(() => !app.Processor.IsDraining);
        app.Processor.Complete();

        // assert
        Assert.True(drainingWhileRunning);
        Assert.False(app.Gate.HasStarted);
        Assert.Equal(1, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Stop_Should_StopDraining_When_AHandlerRunsFor20Seconds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        app.Processor.Stop();

        // act
        app.Time.Advance(TimeSpan.FromSeconds(19));
        var drainingBefore = app.Processor.IsDraining;
        app.Time.Advance(TimeSpan.FromSeconds(1));

        // assert
        Assert.True(drainingBefore);
        Assert.False(app.Processor.IsDraining);
        running.Succeed();
    }

    [Fact]
    public async Task Commit_Should_NotHoldUpReading_When_ItDoesNotReturn()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        var hanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var commits = 0;
        app.Source.Commit = _ =>
        {
            commits++;
            return hanging.Task;
        };

        // act
        app.CommitInterval();
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);
        app.CommitInterval();
        app.Receive(0, 2);
        var next = await app.Gate.NextAsync();
        var whileHanging = commits;

        // Answered before the asserts, or the final commit of a failed test would wait forever.
        hanging.SetResult();

        // assert
        Assert.Equal(1, whileHanging);
        Assert.Equal(2, next.Offset);
        next.Succeed();
    }

    [Fact]
    public async Task Revoke_Should_CommitAfterTheCommitInFlight_When_OneIsStillRunning()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Source.Commit = batch => batch[0].Offset == 1 ? first.Task : Task.CompletedTask;
        app.CommitInterval();
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);

        // act
        var revoke = Task.Run(() => app.Processor.Revoke([0], TestToken), TestToken);
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(5));
        var storedWhileFirstRuns = app.Source.CommittedOffset(0);
        first.SetResult();
        await revoke.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Equal(0, storedWhileFirstRuns);
        Assert.Equal(2, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Revoke_Should_NeverSendItsCommit_When_TheCommitInFlightOutlastsTheDeadline()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        var first = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new ConcurrentQueue<long>();
        app.Source.Commit = batch =>
        {
            sent.Enqueue(batch[0].Offset);
            return first.Task;
        };
        app.CommitInterval();
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);

        // act
        var revoke = Task.Run(() => app.Processor.Revoke([0], TestToken), TestToken);
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(5));
        app.Time.Advance(TimeSpan.FromSeconds(5));
        await revoke.WaitAsync(StreamProcessorHarness.Timeout, TestToken);
        first.SetResult();

        // assert
        Assert.Equal([1L], sent);
        Assert.Equal(1, app.Processor.CommitFailures);
    }

    [Fact]
    public async Task Complete_Should_NotCountTheRecord_When_CancelledHandlerReturns()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        var assignment = app.Processor.GetAssignment(0)!;
        await using var registration = running.CancellationToken.Register(running.Succeed);

        // act
        app.Processor.Stop();
        app.Processor.Complete();
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Null(assignment.Finished);
        Assert.Equal(0, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Complete_Should_GiveUpAfterFiveSeconds_When_TheCommitHangs()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        var hanging = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Source.Commit = _ => hanging.Task;

        // act
        var complete = Task.Run(app.Processor.Complete, TestToken);
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(5));
        var endedEarly = complete.IsCompleted;
        app.Time.Advance(TimeSpan.FromSeconds(5));
        await complete.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.False(endedEarly);
        Assert.Equal(1, app.Processor.CommitFailures);
    }

    [Fact]
    public async Task Receive_Should_HoldTheRecord_When_TheStartIsNotConfirmed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var committed = new TaskCompletionSource<long?>(TaskCreationOptions.RunContinuationsAsynchronously);
        app.Source.GetCommitted = _ => committed.Task;
        app.Processor.Assign(0, isNew: false);
        app.Processor.Tick();

        // act
        app.Receive(0, 5);
        var finishedEarly = app.Processor.GetAssignment(0)!.Finished;
        var startedEarly = app.Gate.HasStarted;
        committed.SetResult(5);
        await app.StartAsync(0);
        var held = await app.Gate.NextAsync();
        held.Succeed();

        // assert
        Assert.Null(finishedEarly);
        Assert.False(startedEarly);
        Assert.Equal(5, held.Offset);
        Assert.Empty(app.Source.Started);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Assign_Should_StartTheClient_When_OnlyTheClientFoundNoPosition(bool reportedAfter)
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 7);
        app.Source.Range = (0, 10);
        app.Processor.Assign(0, isNew: false);

        // act
        if (!reportedAfter)
        {
            app.Processor.ReportNoPosition(0);
        }

        await app.StartAsync(0);

        if (reportedAfter)
        {
            app.Processor.ReportNoPosition(0);
            await app.StartAsync(0);
        }

        app.Receive(0, 7);
        var record = await app.Gate.NextAsync();
        record.Succeed();

        // assert
        Assert.Equal([(0, 7L)], app.Source.Started);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task Assign_Should_StartAtTheResolvedOffset_When_OnlyTheClientFoundAPosition()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.StartOffset = 3;
        app.Processor.Assign(0, isNew: false);
        app.Receive(0, 9);

        // act
        await app.StartAsync(0);
        var startedHeldRecord = app.Gate.HasStarted;
        app.Receive(0, 3);
        var record = await app.Gate.NextAsync();
        record.Succeed();

        // assert
        Assert.False(startedHeldRecord);
        Assert.Equal([(0, 3L)], app.Source.Started);
        Assert.Equal(3, record.Offset);
    }

    [Fact]
    public async Task Assign_Should_ResumeThePartition_When_ItWasGivenUpWhilePaused()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 1);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.Processor.Revoke([0], TestToken);

        // act
        app.Processor.Assign(0, isNew: false);

        // assert
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task Assign_Should_ReportTheEarlierHandler_When_ItDoesNotEndFor20Seconds()
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: log.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var stuck = await app.Gate.NextAsync();
        app.Processor.Lose([0]);
        app.Processor.Assign(0, isNew: false);
        var assignment = app.Processor.GetAssignment(0)!;
        await WaitForTimerAsync(app, TimeSpan.FromSeconds(20));

        // act
        app.Time.Advance(TimeSpan.FromSeconds(20));
        await StreamProcessorHarness.WaitUntilAsync(() => log.Errors.Count > 0);
        var reported = assignment.IsHeldByEarlierHandler;
        var startedEarly = assignment.Start!.IsCompleted;
        stuck.Succeed();
        await app.StartAsync(0);

        // assert
        Assert.True(reported);
        Assert.False(startedEarly);
        Assert.False(assignment.IsHeldByEarlierHandler);
        Assert.Equal(
            "A handler of an earlier assignment of 'orders' partition 0 has not ended. No record of the "
            + "partition runs for the group 'billing' until it does.",
            Assert.Single(log.Errors));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_RetryTheRecord_When_TheLogProviderThrows(bool onLevelCheck)
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            maxConcurrency: 1,
            configureServices: log.Register);
        await app.AssignAsync(0, 1);
        app.Receive(0, 0);
        var first = await app.Gate.NextAsync();
        log.ThrowsOnLevelCheck = onLevelCheck;
        log.Throws = !onLevelCheck;

        // act
        first.Fail();
        app.Time.Advance(await app.Time.NextTimerAsync());
        var again = await app.Gate.NextAsync();
        again.Succeed();
        app.Receive(1, 0);
        var other = await app.Gate.NextAsync();
        other.Succeed();

        // assert
        Assert.Equal((0, 1), (again.Partition, other.Partition));
    }

    [Fact]
    public async Task Assign_Should_LookUpAgain_When_TheLogProviderThrows()
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: log.Register);
        var attempts = 0;
        app.Source.GetCommitted = _ => Interlocked.Increment(ref attempts) == 1
            ? Task.FromException<long?>(new TimeoutException())
            : Task.FromResult<long?>(7);
        log.Throws = true;

        // act
        app.Processor.Assign(0, isNew: false);
        app.Time.Advance(await app.Time.NextTimerAsync());
        await app.StartAsync(0);
        app.Receive(0, 7);
        var record = await app.Gate.NextAsync();
        record.Succeed();

        // assert
        Assert.Equal(7, record.Offset);
    }

    [Fact]
    public async Task Tick_Should_NotThrow_When_TheLogProviderThrows()
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: log.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.Source.Commit = static _ => Task.FromException(new TimeoutException());
        log.Throws = true;

        // act
        app.CommitInterval();
        var error = Record.Exception(app.Processor.Tick);
        app.Source.Commit = null;

        // assert
        Assert.Null(error);
        Assert.Equal(1, app.Processor.CommitFailures);
    }

    [Fact]
    public async Task Receive_Should_IgnoreTheRecord_When_ItWasReadBefore()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);

        // act
        app.Receive(0, 0, 1);
        var next = await app.Gate.NextAsync();
        next.Succeed();

        // assert
        Assert.Equal(1, next.Offset);
    }

    [Fact]
    public async Task Receive_Should_PauseAPartitionEarlier_When_MorePartitionsAreOwned()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 100);
        await app.AssignAsync(0);
        app.ReceiveSized(0, 0, size: 60);
        int[] pausedAlone = [.. app.Source.Paused];

        // act
        await app.AssignAsync(1);
        app.ReceiveSized(0, 1, size: 1);

        // assert
        Assert.Empty(pausedAlone);
        Assert.Equal([0], app.Source.Paused);
    }

    [Fact]
    public async Task Receive_Should_RunTheRecord_When_ItIsLargerThanTheShareOfItsPartition()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 100);
        await app.AssignAsync(0);

        // act
        app.ReceiveSized(0, 0, size: 500);
        int[] pausedWhileBuffered = [.. app.Source.Paused];
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.Processor.Tick();

        // assert
        Assert.Equal([0], pausedWhileBuffered);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task ReportNoPosition_Should_ContinueAtTheFirstRecord_When_TheStartIsNotConfirmed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Range = (10, 20);
        app.Processor.Assign(0, isNew: false);

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // The client cannot read at the stored position either when it is assigned with it.
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // assert
        Assert.Equal([(0, 5L), (0, 10L)], app.Source.Started);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task ReportUnreadable_Should_ReadAgainFromTheNextRecord_When_ThePauseHasPassed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);

        // act
        app.Processor.ReportUnreadable(0, new InvalidOperationException());
        app.Receive(0, 3);
        (await app.Gate.NextAsync()).Succeed();
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);
        app.Time.Advance(TimeSpan.FromSeconds(0.999));
        app.Processor.Tick();
        var soughtEarly = app.Source.Sought.Count;
        int[] pausedEarly = [.. app.Source.Paused];
        app.Time.Advance(TimeSpan.FromMilliseconds(1));
        app.Processor.Tick();
        app.Receive(0, 2);
        var next = await app.Gate.NextAsync();
        next.Succeed();

        // assert
        Assert.Equal(0, soughtEarly);
        Assert.Equal([0], pausedEarly);
        Assert.Equal([(0, 2L)], app.Source.Sought);
        Assert.Empty(app.Source.Paused);
        Assert.Equal(2, next.Offset);
    }

    [Fact]
    public async Task ReportUnreadable_Should_DoubleThePauseUpTo30Seconds_Until_ARecordIsRead()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 4);
        await app.AssignAsync(0);
        var assignment = app.Processor.GetAssignment(0)!;
        var error = new InvalidOperationException();
        var pauses = new List<double>();

        // act
        for (var i = 0; i < 7; i++)
        {
            app.Processor.ReportUnreadable(0, error);
            var pause = await app.Time.NextTimerAsync();
            pauses.Add(pause.TotalSeconds);
            app.Time.Advance(pause);
            app.Processor.Tick();
        }

        var failureBeforeRead = assignment.ReadFailure;
        app.Receive(0, 4);
        var failureAfterRead = assignment.ReadFailure;
        (await app.Gate.NextAsync()).Succeed();
        app.Processor.ReportUnreadable(0, error);
        var again = await app.Time.NextTimerAsync();

        // assert
        Assert.Equal([1, 2, 4, 8, 16, 30, 30], pauses);
        Assert.Equal(Enumerable.Repeat((0, 4L), 7), app.Source.Sought);
        Assert.Same(error, failureBeforeRead);
        Assert.Null(failureAfterRead);
        Assert.Equal(TimeSpan.FromSeconds(1), again);
    }

    [Fact]
    public async Task ReportUnreadable_Should_RunTheHeldRecords_When_TheStartIsNotConfirmed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 4);
        app.Processor.Assign(0, isNew: false);
        app.Receive(0, 4);

        // act
        app.Processor.ReportUnreadable(0, new InvalidOperationException());
        app.Receive(0, 6);
        await app.StartAsync(0);
        var held = await app.Gate.NextAsync();
        held.Succeed();
        await app.WaitForPositionAsync(0, 5);
        app.Time.Advance(TimeSpan.FromSeconds(1));
        app.Processor.Tick();

        // assert
        Assert.Equal(4, held.Offset);
        Assert.False(app.Gate.HasStarted);
        Assert.Equal([(0, 5L)], app.Source.Sought);
    }

    [Fact]
    public async Task ReportNoPosition_Should_StartAgain_When_TheUnreadableDataWasDeleted()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Range = (10, 20);
        await app.AssignAsync(0);
        app.Processor.ReportUnreadable(0, new InvalidOperationException());

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);
        app.Time.Advance(TimeSpan.FromSeconds(1));
        app.Processor.Tick();

        // assert
        Assert.Equal([(0, 10L)], app.Source.Started);
        Assert.Empty(app.Source.Sought);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task ReportNoPosition_Should_LeaveThePartition_When_ItWasTruncatedBehindTheRecordsRead()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Range = (0, 6);
        await app.AssignAsync(0);
        app.Receive(0, 5, 6, 7);

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // assert
        Assert.True(app.Processor.GetAssignment(0)!.IsStalled);
        Assert.Empty(app.Source.Started);
    }

    [Fact]
    public async Task ReportNoPosition_Should_ReadFromTheNextRecordAfterThePause_When_DataCannotBeRead()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Range = (0, 10);
        await app.AssignAsync(0);
        app.Receive(0, 5);
        app.Processor.ReportUnreadable(0, new InvalidOperationException());

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);
        var startedEarly = app.Source.Started.Count;
        app.Time.Advance(TimeSpan.FromSeconds(1));
        app.Processor.Tick();

        // assert
        Assert.Equal(0, startedEarly);
        Assert.Equal([(0, 6L)], app.Source.Started);
        Assert.False(app.Processor.GetAssignment(0)!.IsStalled);
    }

    [Fact]
    public async Task ReportNoPosition_Should_ContinueAtTheNextRecord_When_NoUnreadableDataWasReported()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Range = (0, 10);
        await app.AssignAsync(0);
        app.Receive(0, 5, 6);

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // assert
        Assert.Equal([(0, 7L)], app.Source.Started);
        Assert.False(app.Processor.GetAssignment(0)!.IsStalled);
    }

    [Fact]
    public async Task ReportErrorWithoutOffset_Should_StartThePartitionsThatAreNotRead_When_StartsAreConfirmed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Store(1, 5);
        app.Source.Store(3, 5);
        app.Source.Range = (0, 10);

        // Partition 2 has no stored position, so it is started at offset 0.
        await app.AssignAsync(0, 1, 2, 3);
        app.Receive(0, 5);
        app.Processor.ReportEnd(1, 5);

        // act
        app.Processor.ReportErrorWithoutOffset();
        await app.StartAsync(3);

        // assert
        Assert.Equal([(2, 0L), (3, 5L)], app.Source.Started);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task ReportErrorWithoutOffset_Should_StartThePartitionsThatAreNotRead_When_StartsArePending()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var committed = new TaskCompletionSource<long?>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        app.Source.GetCommitted = _ => committed.Task;
        app.Processor.Assign(0, isNew: false);
        app.Processor.Assign(1, isNew: false);
        app.Processor.Assign(2, isNew: false);
        app.Receive(0, 5);
        app.Processor.ReportEnd(1, 0);

        // act
        app.Processor.ReportErrorWithoutOffset();
        committed.SetResult(5);
        await app.StartAsync(0);
        await app.StartAsync(1);
        await app.StartAsync(2);
        var held = await app.Gate.NextAsync();
        held.Succeed();

        // assert
        Assert.Equal([(2, 5L)], app.Source.Started);
        Assert.Equal((0, 5L), (held.Partition, held.Offset));
    }

    [Fact]
    public async Task ReportErrorWithoutOffset_Should_LeaveThePartition_When_ItStandsStill()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 50);
        app.Source.Range = (0, 20);
        await app.AssignAsync(0);
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // The position is in range again, so a new lookup would start the partition.
        app.Source.Range = (0, 60);

        // act
        app.Processor.ReportErrorWithoutOffset();

        // assert
        Assert.True(app.Processor.GetAssignment(0)!.IsStalled);
        Assert.Null(app.Processor.GetAssignment(0)!.Start);
    }

    [Fact]
    public async Task ReportNoPosition_Should_DropTheRecords_Until_ThePartitionIsStarted()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 5);
        app.Source.Range = (0, 10);
        await app.AssignAsync(0);

        // act
        app.Processor.ReportNoPosition(0);
        app.Receive(0, 5);

        // assert
        Assert.Equal(0, app.Processor.GetAssignment(0)!.BufferedBytes);
    }

    [Fact]
    public async Task Tick_Should_WaitOneSecond_When_TheClientRefusesToStartAPartition()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Refuses = true;
        app.Processor.Assign(0, isNew: false);
        await app.StartAsync(0);

        // act
        app.Time.Advance(TimeSpan.FromMilliseconds(999));
        app.Processor.Tick();
        var refusedEarly = app.Source.Refused;
        app.Source.Refuses = false;
        app.Time.Advance(TimeSpan.FromMilliseconds(1));
        app.Processor.Tick();
        app.Receive(0, 0);
        var record = await app.Gate.NextAsync();
        record.Succeed();

        // assert
        Assert.Equal(1, refusedEarly);
        Assert.Equal([(0, 0L)], app.Source.Started);
    }

    [Fact]
    public async Task Tick_Should_WaitOneSecond_When_TheClientRefusesToMoveAPartition()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 4);
        await app.AssignAsync(0);
        app.Processor.ReportUnreadable(0, new InvalidOperationException());
        app.Source.Refuses = true;
        app.Time.Advance(TimeSpan.FromSeconds(1));
        app.Processor.Tick();

        // act
        app.Time.Advance(TimeSpan.FromMilliseconds(999));
        app.Processor.Tick();
        var refusedEarly = app.Source.Refused;
        int[] pausedWhileRefused = [.. app.Source.Paused];
        app.Source.Refuses = false;
        app.Time.Advance(TimeSpan.FromMilliseconds(1));
        app.Processor.Tick();

        // assert
        Assert.Equal(1, refusedEarly);
        Assert.Equal([0], pausedWhileRefused);
        Assert.Equal([(0, 4L)], app.Source.Sought);
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task ReportEnd_Should_ClearTheReadFailure_When_ThePartitionIsReadAgain()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 4);
        await app.AssignAsync(0);
        var assignment = app.Processor.GetAssignment(0)!;
        var error = new InvalidOperationException();
        app.Processor.ReportUnreadable(0, error);
        await app.Time.NextTimerAsync();

        // act
        app.Processor.ReportEnd(0, 4);
        var failureWhileWaiting = assignment.ReadFailure;
        app.Time.Advance(TimeSpan.FromSeconds(1));
        app.Processor.Tick();
        app.Processor.ReportEnd(0, 4);
        var failureAfterTheEnd = assignment.ReadFailure;
        app.Processor.ReportUnreadable(0, error);
        var pause = await app.Time.NextTimerAsync();

        // assert
        Assert.Same(error, failureWhileWaiting);
        Assert.Null(failureAfterTheEnd);
        Assert.Equal(TimeSpan.FromSeconds(1), pause);
    }

    [Fact]
    public async Task Assign_Should_KeepTheLookupFailure_Until_ALookupSucceeds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var failure = new TimeoutException();
        var attempts = 0;
        app.Source.GetCommitted = _ => Interlocked.Increment(ref attempts) == 1
            ? Task.FromException<long?>(failure)
            : Task.FromResult<long?>(7);

        // act
        app.Processor.Assign(0, isNew: false);
        var pause = await app.Time.NextTimerAsync();
        var whileFailing = app.Processor.GetAssignment(0)!.LookupFailure;
        app.Time.Advance(pause);
        await app.StartAsync(0);

        // assert
        Assert.Same(failure, whileFailing);
        Assert.Null(app.Processor.GetAssignment(0)!.LookupFailure);
    }

    [Fact]
    public async Task Revoke_Should_GiveTheOtherPartitionsMoreOfTheBuffer_When_APartitionIsGivenUp()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 100);
        await app.AssignAsync(0, 1);

        // act
        app.Processor.Revoke([1], TestToken);
        app.ReceiveSized(0, 0, size: 60);

        // assert
        Assert.Empty(app.Source.Paused);
    }

    [Fact]
    public async Task StopTimeout_Should_CoverTheHandlersAndTheLastCommit()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();

        // act
        var timeout = app.Processor.StopTimeout;

        // assert
        Assert.Equal(TimeSpan.FromSeconds(25), timeout);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GiveUp_Should_TryTheLastCommitAgain_When_ItIsRefused(bool revoke)
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: log.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        var attempts = 0;
        app.Source.Commit = _ => Interlocked.Increment(ref attempts) < 3
            ? Task.FromException(new TimeoutException())
            : Task.CompletedTask;

        // act
        var giveUp = Task.Run(
            () =>
            {
                if (revoke)
                {
                    app.Processor.Revoke([0], TestToken);
                }
                else
                {
                    app.Processor.Complete();
                }
            },
            TestToken);

        for (var i = 0; i < 2; i++)
        {
            await WaitForTimerAsync(app, TimeSpan.FromMilliseconds(100));
            app.Time.Advance(TimeSpan.FromMilliseconds(100));
        }

        await giveUp.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Equal(1, app.Source.CommittedOffset(0));
        Assert.Equal(0, app.Processor.CommitFailures);
        Assert.Empty(log.Errors);
    }

    [Fact]
    public async Task Complete_Should_LogTheLastAnswerOnce_When_TheCommitIsRefusedUntilTheDeadline()
    {
        // arrange
        var log = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: log.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        var answers = new ConcurrentQueue<Exception>();
        app.Source.Commit = _ =>
        {
            var answer = new TimeoutException();
            answers.Enqueue(answer);
            return Task.FromException(answer);
        };

        // act
        var complete = Task.Run(app.Processor.Complete, TestToken);

        for (var i = 0; i < 49; i++)
        {
            await WaitForTimerAsync(app, TimeSpan.FromMilliseconds(100));
            app.Time.Advance(TimeSpan.FromMilliseconds(100));
        }

        await WaitForTimerAsync(app, TimeSpan.FromMilliseconds(100));
        var endedEarly = complete.IsCompleted;
        app.Time.Advance(TimeSpan.FromMilliseconds(100));
        await complete.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.False(endedEarly);
        Assert.Equal(
            "The last positions of the group 'billing' on 'orders' could not be committed. The "
            + "records after the stored positions run again.",
            Assert.Single(log.Errors));
        Assert.Same(answers.Last(), Assert.Single(log.Exceptions));
        Assert.Equal(1, app.Processor.CommitFailures);
    }

    private static async Task<Execution> NextOfAsync(StreamProcessorHarness app, int partition)
    {
        var execution = await app.Gate.NextAsync();

        while (execution.Partition != partition)
        {
            execution.Succeed();
            execution = await app.Gate.NextAsync();
        }

        return execution;
    }

    private static async Task WaitForTimerAsync(StreamProcessorHarness app, TimeSpan dueTime)
    {
        while (await app.Time.NextTimerAsync() != dueTime)
        {
        }
    }
}
