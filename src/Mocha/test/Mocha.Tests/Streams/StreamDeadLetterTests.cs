using System.Runtime.CompilerServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Tests.Streams;

public sealed class StreamDeadLetterTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Fail_Should_DeadLetterTheRecordAndGoOn_When_TheEndpointDeadLetters()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);

        // act
        (await app.Gate.NextAsync()).Fail();
        var next = await app.Gate.NextAsync();
        next.Succeed();
        await app.WaitForPositionAsync(0, 2);

        // assert
        var (record, failure) = Assert.Single(app.DeadLetters.Written);
        Assert.Equal((1L, 0L), (next.Offset, record.Offset));
        Assert.Equal("Failed by the test.", failure.Message);
    }

    [Theory]
    [InlineData("the endpoint")]
    [InlineData("a rule of the policy")]
    public async Task Fail_Should_LogAnError_When_TheRecordIsDeadLettered(string decidedBy)
    {
        // arrange
        var byRule = decidedBy == "a rule of the policy";
        var logs = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: logs.Register,
            deadLetters: !byRule,
            configureBus: b => b.AddResilience(p => p.On<TimeoutException>().DeadLetter()));
        await app.AssignAsync(0);
        app.Receive(0, 0);

        // act
        (await app.Gate.NextAsync()).Fail(byRule ? new TimeoutException() : new InvalidOperationException());
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Equal(
            [
                "The record of 'orders' partition 0 at offset 0 failed for the group 'billing'. It is "
                    + "dead-lettered."
            ],
            logs.Errors);
    }

    [Fact]
    public async Task Fail_Should_WriteOnlyTheCopyAgain_When_TheCopyCannotBeWritten()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: logs.Register,
            deadLetters: true);
        var attempts = 0;
        app.DeadLetters.Write = _ => ++attempts < 3
            ? Task.FromException(new TimeoutException())
            : Task.CompletedTask;
        await app.AssignAsync(0);
        app.Receive(0, 0);

        // act
        (await app.Gate.NextAsync()).Fail();
        var first = await app.Time.NextTimerAsync();
        var finishedWhileNotWritten = app.Processor.GetAssignment(0)!.Finished;
        app.Time.Advance(first);
        var second = await app.Time.NextTimerAsync();
        app.Time.Advance(second);
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Null(finishedWhileNotWritten);
        Assert.Equal((1d, 2d), (first.TotalSeconds, second.TotalSeconds));
        Assert.Equal(3, app.DeadLetters.Written.Count);
        Assert.False(app.Gate.HasStarted);
        Assert.Equal(
            [
                "The record of 'orders' partition 0 at offset 0 failed for the group 'billing'. It is "
                    + "dead-lettered."
            ],
            logs.Errors.Where(e => e.EndsWith("It is dead-lettered.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Stop_Should_GiveUpTheCopy_When_ItIsNotConfirmed()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        var written = new TaskCompletionSource();
        app.DeadLetters.Write = _ => written.Task;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);

        // act
        app.Processor.Stop();
        var draining = app.Processor.IsDraining;
        app.Advance(TimeSpan.FromSeconds(20));
        var drainingAfterTheLimit = app.Processor.IsDraining;
        app.Processor.Complete();
        written.SetResult();

        // assert
        Assert.True(draining);
        Assert.False(drainingAfterTheLimit);

        // The position that was stored before the record ran.
        Assert.Equal(0, app.Source.CommittedOffset(0));
    }

    [Fact]
    public async Task Assign_Should_RunTheRecordAgain_When_ItsCopyWasNotWrittenBeforeAHandover()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        app.DeadLetters.Write = _ => Task.FromException(new TimeoutException());
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // act
        app.Processor.Lose([0]);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var again = await app.Gate.NextAsync();
        again.Succeed();

        // assert
        Assert.Equal(0, again.Offset);
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Fail_Should_BlockAfterExactlyTenDeadLetters_When_ManyPartitionsFailAtOnce()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(maxConcurrency: 16, deadLetters: true);
        var partitions = Enumerable.Range(0, 14).ToArray();
        await app.AssignAsync(partitions);

        foreach (var partition in partitions)
        {
            app.Receive(partition, 0);
        }

        var running = new List<Execution>();

        foreach (var _ in partitions)
        {
            running.Add(await app.Gate.NextAsync());
        }

        // act
        Parallel.ForEach(running, execution => execution.Fail());
        await StreamProcessorHarness.WaitUntilAsync(
            () => app.Processor.GetPartitions().Count(p => p.Status.Failure is not null) == 4
                && app.DeadLetters.Written.Count == 10);

        // assert
        Assert.Equal(10, partitions.Count(p => app.Processor.GetAssignment(p)!.Finished == 1));
    }

    [Fact]
    public async Task Succeed_Should_ReleaseTheBrake_When_ARecordWasHandled()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: logs.Register,
            deadLetters: true);
        await app.AssignAsync(0);
        app.Receive(0, [.. Enumerable.Range(0, 12).Select(o => (long)o)]);
        await FailAsync(app, 11);
        await app.Time.NextTimerAsync();

        // act
        app.Time.Advance(TimeSpan.FromSeconds(1));
        (await app.Gate.NextAsync()).Succeed();
        (await app.Gate.NextAsync()).Fail();
        await app.WaitForPositionAsync(0, 12);

        // assert
        Assert.Equal(
            [0L, 1L, 2L, 3L, 4L, 5L, 6L, 7L, 8L, 9L, 11L],
            app.DeadLetters.Written.Select(w => w.Record.Offset));
        Assert.Equal(
            [
                "10 records of 'orders' were dead-lettered in a row for the group 'billing'. A record that "
                    + "fails now blocks its partition, until a record succeeds."
            ],
            logs.Errors.Where(e => e.StartsWith("10 records", StringComparison.Ordinal)));
        Assert.Equal(
            [
                "A record of 'orders' succeeded for the group 'billing', so failed records are "
                    + "dead-lettered again."
            ],
            logs.Warnings.Where(e => e.EndsWith("again.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Succeed_Should_LogNoRelease_When_TheBrakeWasNotOn()
    {
        // arrange
        var logs = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: logs.Register,
            deadLetters: true);
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        (await app.Gate.NextAsync()).Fail();

        // act
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 2);

        // assert
        Assert.Equal([], logs.Warnings.Where(e => e.EndsWith("again.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Succeed_Should_KeepTheCount_When_NoHandlerHandledTheRecord()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        await app.AssignAsync(0);
        app.Receive(0, [.. Enumerable.Range(0, 12).Select(o => (long)o)]);
        await FailAsync(app, 9);

        // act
        (await app.Gate.NextAsync()).PassOver();
        await FailAsync(app, 2);
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(10, app.DeadLetters.Written.Count);
        Assert.Equal(11, app.Processor.GetAssignment(0)!.Finished);
    }

    [Fact]
    public async Task Succeed_Should_KeepTheCount_When_ACancelledHandlerReturns()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        await app.AssignAsync(0, 1);
        var revoked = app.Processor.GetAssignment(1)!;
        app.Receive(1, 0);
        var running = await app.Gate.NextAsync();
        app.Receive(0, [.. Enumerable.Range(0, 11).Select(o => (long)o)]);
        await FailAsync(app, 10);
        await using var registration = running.CancellationToken.Register(running.Succeed);

        // act
        app.Processor.Revoke([1], new CancellationToken(canceled: true));

        // The runner is done with the return of the cancelled handler.
        await revoked.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(10, app.DeadLetters.Written.Count);
        Assert.Equal(10, app.Processor.GetAssignment(0)!.Finished);
    }

    [Fact]
    public async Task Fail_Should_NotCountACopyTwice_When_TheCopyIsWrittenAgain()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        var failures = 3;
        app.DeadLetters.Write = _ => failures-- > 0
            ? Task.FromException(new TimeoutException())
            : Task.CompletedTask;
        await app.AssignAsync(0);
        app.Receive(0, [.. Enumerable.Range(0, 11).Select(o => (long)o)]);
        await FailAsync(app, 1);

        for (var i = 0; i < 3; i++)
        {
            app.Time.Advance(await app.Time.NextTimerAsync());
        }

        // act
        await FailAsync(app, 10);
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(10, app.Processor.GetAssignment(0)!.Finished);
        Assert.Equal(13, app.DeadLetters.Written.Count);
    }

    [Fact]
    public async Task Fail_Should_NeitherCountNorBlock_When_ARuleOfThePolicyDeadLetters()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(
            deadLetters: true,
            configureBus: b => b.AddResilience(p => p.On<TimeoutException>().DeadLetter()));
        await app.AssignAsync(0);
        app.Receive(0, [.. Enumerable.Range(0, 24).Select(o => (long)o)]);

        // act
        for (var i = 0; i < 12; i++)
        {
            (await app.Gate.NextAsync()).Fail(new TimeoutException());
        }

        await FailAsync(app, 10);
        (await app.Gate.NextAsync()).Fail(new TimeoutException());
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(23, app.DeadLetters.Written.Count);
        Assert.Equal(23, app.Processor.GetAssignment(0)!.Finished);
    }

    [Fact]
    public async Task Fail_Should_NotHoldTheReadingThreadUp_When_APredicateOfARuleTakesLong()
    {
        // arrange
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var answer = new ManualResetEventSlim();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureBus: b => b.AddResilience(
                p => p.On<TimeoutException>(
                        _ =>
                        {
                            asked.TrySetResult();
                            answer.Wait(StreamProcessorHarness.Timeout);
                            return true;
                        })
                    .DeadLetter()));
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail(new TimeoutException());
        await asked.Task.WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // act
        var reading = Task.Run(() => app.Receive(0, 1), TestToken);
        var isReadInTime = await Task.WhenAny(reading, Task.Delay(TimeSpan.FromSeconds(5), TestToken)) == reading;
        answer.Set();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.True(isReadInTime);
    }

    [Fact]
    public async Task Fail_Should_BlockThePartition_When_APredicateOfARuleThrows()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureBus: b => b.AddResilience(
                p => p.On<TimeoutException>(_ => throw new InvalidOperationException()).DeadLetter()));
        await app.AssignAsync(0);
        app.Receive(0, 0);

        // act
        (await app.Gate.NextAsync()).Fail(new TimeoutException());
        app.Time.Advance(await app.Time.NextTimerAsync());
        var again = await app.Gate.NextAsync();
        again.Succeed();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Equal(0, again.Offset);
        Assert.Empty(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WriteTheCopyWithTheBlockingFailure_When_TheRecordPauses()
    {
        // arrange
        var settings = new ReleaseSettings();
        var logs = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: services =>
            {
                settings.Register(services);
                logs.Register(services);
            });
        await app.AssignAsync(0);
        app.Receive(0, 0, 1);
        var failure = new InvalidOperationException("The cause.");
        (await app.Gate.NextAsync()).Fail(failure);
        await app.Time.NextTimerAsync();

        // act
        settings.Release(partition: "0", offset: "0");
        var next = await app.Gate.NextAsync();
        next.Succeed();

        // assert
        Assert.Equal(1, next.Offset);
        Assert.Same(failure, Assert.Single(app.DeadLetters.Written).Failure);
        Assert.Equal(
            [
                "The record of 'orders' partition 0 at offset 0 was released for the group 'billing'. It is "
                    + "dead-lettered."
            ],
            logs.Warnings.Where(w => w.Contains("released", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Release_Should_WaitForTheFailure_When_TheRecordRuns()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();

        // act
        settings.Release(partition: "0", offset: "0");
        var writtenWhileItRuns = app.DeadLetters.Written.Count;
        running.Fail();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Equal(0, writtenWhileItRuns);
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_LetTheRecordRunOnce_When_ItWasListedBeforeItFailed()
    {
        // arrange
        var settings = new ReleaseSettings();
        settings.Release(partition: "0", offset: "0");
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        await app.AssignAsync(0);

        // act
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Single(app.DeadLetters.Written);
        Assert.False(app.Gate.HasStarted);
    }

    [Fact]
    public async Task Release_Should_HaveNoEffect_When_TheRecordSucceeds()
    {
        // arrange
        var settings = new ReleaseSettings();
        settings.Release(partition: "0", offset: "0");
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        await app.AssignAsync(0);

        // act
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Empty(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WriteTheCopy_When_TheBrakeIsOn()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: settings.Register,
            deadLetters: true);
        await app.AssignAsync(0);
        app.Receive(0, [.. Enumerable.Range(0, 12).Select(o => (long)o)]);
        await FailAsync(app, 11);
        await app.Time.NextTimerAsync();

        // act
        settings.Release(partition: "0", offset: "10");
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // assert
        // The released record did not reset the count, so the one after it blocks.
        Assert.Equal(11, app.DeadLetters.Written.Count);
        Assert.Equal(11, app.Processor.GetAssignment(0)!.Finished);
    }

    [Fact]
    public async Task Release_Should_WarnOnce_When_AnEntryHasNoNumber()
    {
        // arrange
        var settings = new ReleaseSettings();
        var logs = new LogRecorder();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: services =>
            {
                settings.Register(services);
                logs.Register(services);
            });

        // act
        settings.Release(partition: "first", offset: "0");
        settings.Release(partition: "first", offset: "0");
        settings.Release(partition: "x", offset: "y", stream: "unknown");

        // assert
        Assert.Equal(
            [
                "A released record of 'orders' for the group 'billing' is ignored, because its partition "
                    + "'first' or its offset '0' is not a number."
            ],
            logs.Warnings.Where(w => w.StartsWith("A released record", StringComparison.Ordinal)));
    }

    [Theory]
    [InlineData("stop")]
    [InlineData("lose")]
    public async Task Release_Should_WriteNoCopy_When_TheAssignmentEnds(string ending)
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // act
        if (ending == "stop")
        {
            app.Processor.Stop();
        }
        else
        {
            app.Processor.Lose([0]);
        }

        settings.Release(partition: "0", offset: "0");
        await Task.Delay(100, TestToken);

        // assert
        Assert.Empty(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WriteOneCopy_When_TheConfigurationChangesWhileItIsWritten()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        var written = new TaskCompletionSource();
        app.DeadLetters.Write = _ => written.Task;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();
        settings.Release(partition: "0", offset: "0");
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);

        // act
        settings.Release(partition: "0", offset: "0");

        // The pause that the release overtook ends while the copy is written.
        app.Time.Advance(TimeSpan.FromSeconds(1));
        await Task.Delay(100, TestToken);
        var startedWhileWritten = app.Gate.HasStarted;
        written.SetResult();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.False(startedWhileWritten);
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WriteNoCopy_While_TheBlockedRecordRunsAgain()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        app.Time.Advance(await app.Time.NextTimerAsync());
        var again = await app.Gate.NextAsync();

        // act
        settings.Release(partition: "0", offset: "0");
        await Task.Delay(100, TestToken);
        var finishedWhileItRan = app.Processor.GetAssignment(0)!.Finished;
        again.Succeed();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Null(finishedWhileItRan);
        Assert.Empty(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_LetTheRecordRun_When_ItWaitsForItsFirstRun()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(
            maxConcurrency: 1,
            configureServices: settings.Register);
        await app.AssignAsync(0, 1);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        app.Receive(1, 0);

        // act
        settings.Release(partition: "1", offset: "0");
        await Task.Delay(100, TestToken);
        running.Succeed();
        var queued = await app.Gate.NextAsync();
        queued.Succeed();
        await app.WaitForPositionAsync(1, 1);

        // assert
        Assert.Equal(1, queued.Partition);
        Assert.Empty(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WriteTheCopy_When_TheRecordWaitsForARunner()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(
            maxConcurrency: 1,
            configureServices: settings.Register);
        await app.AssignAsync(0, 1);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        var pause = await app.Time.NextTimerAsync();
        app.Receive(1, 0);
        var running = await app.Gate.NextAsync();
        app.Time.Advance(pause);
        await Task.Delay(100, TestToken);

        // act
        settings.Release(partition: "0", offset: "0");
        await app.WaitForPositionAsync(0, 1);
        running.Succeed();
        await app.WaitForPositionAsync(1, 1);

        // assert
        Assert.False(app.Gate.HasStarted);
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WaitForThePause_When_TheCopyCouldNotBeWritten()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        app.DeadLetters.Write = _ => Task.FromException(new TimeoutException());
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        app.Time.Advance(await app.Time.NextTimerAsync());
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();
        settings.Release(partition: "0", offset: "0");
        var pause = await app.Time.NextTimerAsync();

        // act
        settings.Release(partition: "0", offset: "0");
        await Task.Delay(100, TestToken);

        // assert
        // The first pause of the copy does not go on from the pauses of the record.
        Assert.Equal(1, pause.TotalSeconds);
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_WriteNoCopy_When_TheEntryNamesAnotherGroup()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        var pause = await app.Time.NextTimerAsync();

        // act
        settings.Release(partition: "0", offset: "0", group: "shipping");
        app.Time.Advance(pause);
        (await app.Gate.NextAsync()).Succeed();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Empty(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Release_Should_NotCountForTheBrake_When_TheRecordIsDeadLettered()
    {
        // arrange
        var settings = new ReleaseSettings();
        settings.Release(partition: "0", offset: "0");
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: settings.Register,
            deadLetters: true);
        await app.AssignAsync(0);
        app.Receive(0, Enumerable.Range(0, 12).Select(i => (long)i).ToArray());

        // act
        // The released record, the ten that the brake lets through, and the one that it holds.
        await FailAsync(app, 12);
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(11, app.DeadLetters.Written.Count);
        Assert.Equal(11, app.Processor.GetAssignment(0)!.Finished);
    }

    [Fact]
    public async Task Stop_Should_EndAtOnce_When_TheCopyFailsDuringTheStop()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        var written = new TaskCompletionSource();
        app.DeadLetters.Write = _ => written.Task;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);
        app.Processor.Stop();

        // act
        written.SetException(new TimeoutException());

        // assert
        // The clock does not move, so the limit of the drain is not what ends it.
        await StreamProcessorHarness.WaitUntilAsync(() => !app.Processor.IsDraining);
    }

    [Fact]
    public async Task Assign_Should_RunTheRecordAgain_When_AHandoverOvertakesACopyThatHangs()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        app.DeadLetters.Write = _ => new TaskCompletionSource().Task;
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);

        // act
        app.Processor.Lose([0]);
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var again = await app.Gate.NextAsync();
        again.Succeed();

        // assert
        Assert.Equal(0, again.Offset);
    }

    [Fact]
    public async Task Fail_Should_LeaveTheRunnerFree_While_TheCopyIsWritten()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(maxConcurrency: 1, deadLetters: true);
        var written = new TaskCompletionSource();
        app.DeadLetters.Write = _ => written.Task;
        await app.AssignAsync(0, 1);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);

        // act
        app.Receive(1, 0);
        var other = await app.Gate.NextAsync();
        other.Succeed();
        written.SetResult();
        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Equal(1, other.Partition);
    }

    [Fact]
    public async Task Release_Should_PauseAsForANewCopy_When_TheRecordFailsAfterTheEntryWasAdded()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        app.DeadLetters.Write = _ => Task.FromException(new TimeoutException());
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        app.Time.Advance(await app.Time.NextTimerAsync());
        var again = await app.Gate.NextAsync();
        settings.Release(partition: "0", offset: "0");

        // act
        again.Fail();
        var pause = await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(1, pause.TotalSeconds);
    }

    [Fact]
    public async Task Release_Should_IgnoreTheEndOfAnEarlierPause_When_TheCopyPauses()
    {
        // arrange
        var settings = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(configureServices: settings.Register);
        app.DeadLetters.Write = _ => Task.FromException(new TimeoutException());
        await app.AssignAsync(0);
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        app.Time.Advance(await app.Time.NextTimerAsync());
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // The record pauses for 2 seconds, of which the release leaves half a second.
        app.Time.Advance(TimeSpan.FromSeconds(1.5));
        settings.Release(partition: "0", offset: "0");
        await app.Time.NextTimerAsync();

        // act
        app.Time.Advance(TimeSpan.FromSeconds(0.5));
        await Task.Delay(100, TestToken);

        // assert
        Assert.Single(app.DeadLetters.Written);
    }

    [Fact]
    public async Task Fail_Should_NotCountForTheBrake_When_TheAssignmentHasEnded()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        await app.AssignAsync(0, 1);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        app.Processor.Lose([0]);

        // act
        running.Fail();
        app.Receive(1, [.. Enumerable.Range(0, 11).Select(o => (long)o)]);
        await FailAsync(app, 11);
        await app.Time.NextTimerAsync();

        // assert
        Assert.Equal(10, app.DeadLetters.Written.Count);
    }

    [Fact]
    public async Task Stop_Should_WriteNoCopy_When_TheRecordFailsDuringTheStop()
    {
        // arrange
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        await app.AssignAsync(0);
        var assignment = app.Processor.GetAssignment(0)!;
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();
        app.Processor.Stop();

        // act
        running.Fail();
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Empty(app.DeadLetters.Written);
        Assert.Null(assignment.Finished);
    }

    [Fact]
    public async Task Release_Should_StartNoCopy_When_TheAssignmentEndsBeforeItIsWritten()
    {
        // arrange
        var logs = new LogRecorder();
        var releases = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: s =>
            {
                releases.Register(s);
                logs.Register(s);
            });
        await app.AssignAsync(0);
        var assignment = app.Processor.GetAssignment(0)!;
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await app.Time.NextTimerAsync();

        // The release is logged between taking the copy and writing it.
        using var taken = new ManualResetEventSlim();
        using var lost = new ManualResetEventSlim();
        logs.OnWarning = () =>
        {
            taken.Set();
            lost.Wait(StreamProcessorHarness.Timeout);
        };
        var reload = Task.Run(() => releases.Release("0", "0"), TestToken);
        taken.Wait(StreamProcessorHarness.Timeout, TestToken);

        // act
        app.Processor.Lose([0]);
        lost.Set();
        await reload;
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        // assert
        Assert.Empty(app.DeadLetters.Written);
    }

    [Theory]
    [InlineData("while it pauses")]
    [InlineData("as it fails")]
    public async Task Release_Should_LogOnlyAWarning_When_ARecordIsReleased(string moment)
    {
        // arrange
        var logs = new LogRecorder();
        var releases = new ReleaseSettings();
        await using var app = await StreamProcessorHarness.CreateAsync(
            configureServices: s =>
            {
                releases.Register(s);
                logs.Register(s);
            });
        await app.AssignAsync(0);
        app.Receive(0, 0);
        var running = await app.Gate.NextAsync();

        // act
        if (moment == "as it fails")
        {
            releases.Release("0", "0");
            running.Fail();
        }
        else
        {
            running.Fail();
            await app.Time.NextTimerAsync();
            releases.Release("0", "0");
        }

        await app.WaitForPositionAsync(0, 1);

        // assert
        Assert.Equal(
            [
                "The record of 'orders' partition 0 at offset 0 was released for the group 'billing'. It is "
                    + "dead-lettered."
            ],
            logs.Warnings);
        Assert.Equal(
            [],
            logs.Errors.Where(e => e.EndsWith("It is dead-lettered.", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Lose_Should_LeaveNoUnobservedException_When_TheCopyFailsAfterwards()
    {
        // arrange
        var failure = new TimeoutException();
        var unobserved = false;
        void Observe(object? sender, UnobservedTaskExceptionEventArgs args)
            => unobserved |= args.Exception.InnerExceptions.Contains(failure);
        TaskScheduler.UnobservedTaskException += Observe;
        await FailACopyThatWasGivenUpAsync(failure);

        // act
        // The exception of a task that nobody has observed is raised when the task is collected.
        for (var i = 0; i < 10; i++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Task.Delay(10, TestToken);
        }

        TaskScheduler.UnobservedTaskException -= Observe;

        // assert
        Assert.False(unobserved);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static async Task FailACopyThatWasGivenUpAsync(Exception failure)
    {
        await using var app = await StreamProcessorHarness.CreateAsync(deadLetters: true);
        var copy = new TaskCompletionSource();
        app.DeadLetters.Write = _ => copy.Task;
        await app.AssignAsync(0);
        var assignment = app.Processor.GetAssignment(0)!;
        app.Receive(0, 0);
        (await app.Gate.NextAsync()).Fail();
        await StreamProcessorHarness.WaitUntilAsync(() => app.DeadLetters.Written.Count == 1);
        app.Processor.Lose([0]);
        await assignment.WhenStopped().WaitAsync(StreamProcessorHarness.Timeout, TestToken);

        copy.SetException(failure);
    }

    private static async Task FailAsync(StreamProcessorHarness app, int records)
    {
        for (var i = 0; i < records; i++)
        {
            (await app.Gate.NextAsync()).Fail();
        }
    }

    /// <summary>
    /// The released records of a configuration that a test reloads.
    /// </summary>
    internal sealed class ReleaseSettings
    {
        private readonly IConfigurationRoot _configuration =
            new ConfigurationBuilder().AddInMemoryCollection().Build();

        public void Register(IServiceCollection services) => services.Configure<StreamOptions>(_configuration);

        public void Release(
            string partition,
            string offset,
            string stream = "orders",
            string group = "billing")
        {
            _configuration["ReleasedRecords:0:Stream"] = stream;
            _configuration["ReleasedRecords:0:Group"] = group;
            _configuration["ReleasedRecords:0:Partition"] = partition;
            _configuration["ReleasedRecords:0:Offset"] = offset;
            _configuration.Reload();
        }
    }
}
