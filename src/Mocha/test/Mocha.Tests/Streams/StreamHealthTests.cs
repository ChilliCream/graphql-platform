namespace Mocha.Tests.Streams;

public sealed class StreamHealthTests
{
    private static readonly TimeSpan s_second = TimeSpan.FromSeconds(1);

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_RecordsAreHandled()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.End = 1;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);

        // act
        Advance(app, seconds: 3600);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportABlockedRecord_When_ItIsBlockedForMoreThan60Seconds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail(new InvalidOperationException("The password is 'secret'."));
        await app.Time.NextTimerAsync();

        // act
        app.Advance(TimeSpan.FromSeconds(60));
        var atSixtySeconds = app.CheckHealth();
        app.Advance(s_second);
        var afterwards = app.CheckHealth();

        // assert
        Assert.Empty(atSixtySeconds);
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "'orders' partition 0 has been blocked at offset 0 for more than 60 seconds for the group "
                        + "'billing' by 'System.InvalidOperationException'.")
            ],
            afterwards);
    }

    [Fact]
    public async Task CheckHealth_Should_ReportAtOnce_When_TheCopyCannotBeWritten()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        app.DeadLetters.Write = _ => Task.FromException(new TimeoutException("The broker is away."));
        await app.AssignAsync(0);
        app.Receive(0, 0);

        // act
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "The dead-letter copy of offset 0 of 'orders' partition 0 cannot be written for the group "
                        + "'billing': 'System.TimeoutException'.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportAtOnce_When_TheStartCannotBeResolved()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.GetCommitted = _ => Task.FromException<long?>(new TimeoutException());

        // act
        app.Processor.Assign(0, isNew: false);
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "The start position of 'orders' partition 0 for the group 'billing' cannot be found: "
                        + "'System.TimeoutException'.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_TheCopyWasWrittenInTheEnd()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        var attempts = 0;
        app.DeadLetters.Write = _ => ++attempts < 2
            ? Task.FromException(new TimeoutException())
            : Task.CompletedTask;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        var pause = await app.Time.NextTimerAsync();

        // act
        app.Time.Advance(pause);
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportAtOnce_When_ThePositionIsBeyondTheEnd()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 50);
        app.Source.Range = (0, 20);
        await app.AssignAsync(0);

        // act
        app.Processor.ReportNoPosition(0);
        await app.StartAsync(0);

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "The position 50 of the group 'billing' on 'orders' partition 0 is beyond the end of the "
                        + "partition.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportAtOnce_When_DataCannotBeRead()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);

        // act
        app.Processor.ReportUnreadable(0, new FormatException());

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "Data of 'orders' partition 0 at offset 0 cannot be read for the group 'billing': "
                        + "'System.FormatException'.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportAtOnce_When_AnEarlierHandlerDoesNotEnd()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var stuck = await app.Gate.NextAsync();
        app.Processor.Lose([0]);
        app.Processor.Assign(0, isNew: false);
        var assignment = app.Processor.GetAssignment(0)!;

        while (await app.Time.NextTimerAsync() != TimeSpan.FromSeconds(20))
        {
        }

        // act
        app.Advance(TimeSpan.FromSeconds(20));
        await StreamProcessorHarness.WaitUntilAsync(() => assignment.IsHeldByEarlierHandler);
        var failures = app.CheckHealth();
        stuck.Succeed();

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "A handler of an earlier assignment of 'orders' partition 0 has not ended, so no record "
                        + "of it runs for the group 'billing'.")
            ],
            failures);
    }

    [Fact]
    public async Task CheckHealth_Should_ReportTheEndpoint_When_CommitsFailForMoreThan60Seconds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 0);
        await app.AssignAsync(0);
        app.Source.Commit = _ => Task.FromException(new TimeoutException("No coordinator."));
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.CommitInterval();

        // act
        Advance(app, seconds: 60);
        var atSixtySeconds = app.CheckHealth();
        Advance(app, seconds: 1);
        var afterwards = app.CheckHealth();
        app.Source.Commit = null;
        Advance(app, seconds: 10);

        // assert
        Assert.Empty(atSixtySeconds);
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders",
                    "The positions of the group 'billing' on 'orders' have not been committed for more than "
                        + "60 seconds: 'System.TimeoutException'.")
            ],
            afterwards);
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportTheEndpoint_When_ItIsNotPolledForMoreThan60Seconds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Processor.Tick();

        // act
        app.Time.Advance(TimeSpan.FromSeconds(60));
        var atSixtySeconds = app.CheckHealth();
        app.Time.Advance(s_second);

        // assert
        Assert.Empty(atSixtySeconds);
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders",
                    "The consumer of 'orders' for the group 'billing' has not polled for more than 60 "
                        + "seconds.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNoProgress_When_UnreadRecordsStayFor60Seconds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.End = 5;
        await app.AssignAsync(0);

        // act
        // The first lookup finds the records after 15 seconds.
        Advance(app, seconds: 75);
        var atSixtySeconds = app.CheckHealth();
        Advance(app, seconds: 1);

        // assert
        Assert.Empty(atSixtySeconds);
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "'orders' partition 0 has unread records from offset 0 for the group 'billing', and none "
                        + "was read for more than 60 seconds.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_NotReportAtOnce_When_APartitionWasIdleForAnHour()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        Advance(app, seconds: 3600);

        // act
        app.Source.End = 1;
        Advance(app, seconds: 15);
        var whenTheRecordIsFound = app.CheckHealth();
        Advance(app, seconds: 61);

        // assert
        Assert.Empty(whenTheRecordIsFound);
        Assert.Single(app.CheckHealth());
    }

    [Theory]
    [InlineData("record")]
    [InlineData("end")]
    public async Task CheckHealth_Should_StartTheTimeAgain_When_SomethingIsRead(string read)
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.End = 5;
        await app.AssignAsync(0);
        Advance(app, seconds: 70);

        // act
        if (read == "record")
        {
            app.Receive(0, 0);
        }
        else
        {
            app.Processor.ReportEnd(0, 3);
        }

        Advance(app, seconds: 60);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_TheEndOfTheClientIsPastTheLastRecord()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.End = 5;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();

        // A transaction marker or compaction leaves offsets without a record.
        app.Processor.ReportEnd(0, 5);

        // act
        Advance(app, seconds: 300);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_MochaHasPausedThePartition()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 1);
        app.Source.End = 5;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        await app.Gate.NextAsync();

        // act
        Advance(app, seconds: 300);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_StartTheTimeAgain_When_MochaReadsThePartitionAgain()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(bufferSize: 1);
        app.Source.End = 5;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        Advance(app, seconds: 300);
        running.Succeed();
        await app.WaitForPositionAsync(0, 1);

        // act
        app.Processor.Tick();

        // assert
        Assert.Empty(app.Source.Paused);
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_NotReportCommits_When_ThePartitionsOfTheFailedCommitAreGone()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 0);
        await app.AssignAsync(0);
        app.Source.Commit = _ => Task.FromException(new TimeoutException());
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.CommitInterval();
        app.Processor.Tick();
        app.Processor.Lose([0]);

        // act
        Advance(app, seconds: 70);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNoProgress_When_AnEndFromBeforeTheStartWasForgotten()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var committed = new TaskCompletionSource<long?>();
        app.Source.GetCommitted = _ => committed.Task;
        app.Source.Range = (0, 20);
        app.Source.End = 20;
        app.Processor.Assign(0, isNew: false);

        // The end that the client reports before the start is known does not count after a rewind.
        app.Processor.ReportEnd(0, 20);
        committed.SetResult(null);
        await app.StartAsync(0);

        // act
        Advance(app, seconds: 76);

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "'orders' partition 0 has unread records from offset 0 for the group 'billing', and none "
                        + "was read for more than 60 seconds.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task Tick_Should_NotLookUpTheEnds_When_TheProcessorStops()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var lookups = 0;
        app.Source.GetEnd = _ =>
        {
            lookups++;
            return Task.FromResult(0L);
        };
        await app.AssignAsync(0);
        app.Processor.Stop();

        // act
        app.Advance(TimeSpan.FromSeconds(15));

        // assert
        Assert.Equal(0, lookups);
    }

    [Fact]
    public async Task CheckHealth_Should_Report_When_TheEndIsUnknownForMoreThan60Seconds()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.GetEnd = _ => Task.FromException<long>(new TimeoutException());
        await app.AssignAsync(0);

        // act
        Advance(app, seconds: 75);
        var atSixtySeconds = app.CheckHealth();
        Advance(app, seconds: 1);

        // assert
        Assert.Empty(atSixtySeconds);
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "The end of 'orders' partition 0 has not been found for more than 60 seconds for the "
                        + "group 'billing', which is at offset 0.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task Tick_Should_LookUpTheEndsOnlyOnce_When_ARoundStillRuns()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        var slow = new TaskCompletionSource<long>();
        var lookups = new List<int>();
        app.Source.GetEnd = partition =>
        {
            lookups.Add(partition);

            return partition == 0 ? slow.Task : Task.FromResult(1L);
        };
        await app.AssignAsync(0, 1);

        // act
        Advance(app, seconds: 45);
        var roundsWhileOneRuns = lookups.Count;
        var endOfTheOther = app.Processor.GetPartitions().Single(p => p.Partition == 1).Status.End;
        app.Processor.Stop();
        app.Processor.Complete();

        // assert
        Assert.Equal((2, 1L), (roundsWhileOneRuns, endOfTheOther));
    }

    [Fact]
    public async Task CheckHealth_Should_CountFromTheFirstFailure_When_ABlockedRecordFailsAgain()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();
        app.Advance(TimeSpan.FromSeconds(40));
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // act
        app.Advance(TimeSpan.FromSeconds(21));

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "'orders' partition 0 has been blocked at offset 0 for more than 60 seconds for the group "
                        + "'billing' by 'System.InvalidOperationException'.")
            ],
            app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_TheEndIsNotAheadAnymore()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.End = 5;
        await app.AssignAsync(0);
        Advance(app, seconds: 15);

        // The partition was truncated.
        app.Source.End = 0;

        // act
        Advance(app, seconds: 90);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_TheEndIsAnsweredBeforeTheStartIsKnown()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.GetCommitted = _ => new TaskCompletionSource<long?>().Task;
        app.Source.End = 5;
        app.Processor.Assign(0, isNew: false);

        // act
        Advance(app, seconds: 90);

        // assert
        Assert.Empty(app.CheckHealth());
    }

    [Fact]
    public async Task CheckHealth_Should_ReportNothing_When_ACommitHasSucceededSinceTheFailure()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync();
        app.Source.Store(0, 0);
        await app.AssignAsync(0);
        app.Source.Commit = _ => Task.FromException(new TimeoutException());
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);
        app.CommitInterval();
        app.Source.Commit = null;
        app.CommitInterval();
        app.Receive(0, 1);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);

        // There is always something to commit, so only the success can end the failure.
        var unanswered = new TaskCompletionSource();
        app.Source.Commit = _ => unanswered.Task;
        app.CommitInterval();

        // act
        Advance(app, seconds: 61);
        var failures = app.CheckHealth();
        unanswered.SetResult();

        // assert
        Assert.Empty(failures);
    }

    [Fact]
    public async Task CheckHealth_Should_LeaveOutTheTypeArguments_When_TheExceptionIsGeneric()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        app.DeadLetters.Write = _ => Task.FromException(new GenericException<string>());
        await app.AssignAsync(0);
        app.Receive(0, 0);

        // act
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(
            [
                new MessageBusHealthFailure(
                    "orders/0",
                    "The dead-letter copy of offset 0 of 'orders' partition 0 cannot be written for the group "
                        + "'billing': 'Mocha.Tests.Streams.StreamHealthTests+GenericException'.")
            ],
            app.CheckHealth());
    }

    private sealed class GenericException<T> : Exception;

    private static void Advance(StreamProcessorHarness app, int seconds)
    {
        for (var i = 0; i < seconds; i++)
        {
            app.Advance(s_second);
        }
    }
}
