using Mocha.Events;
using Xunit.Sdk;

namespace Mocha.Testing.Tests;

public sealed class RunFailureReportingTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RunAsync_Should_FailWithTimeline_When_RequestInTheActionFails(bool allowFailures)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddRequestHandler<Find, Book>(
                _ => throw new InvalidOperationException("catalog offline")),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async bus => await bus.RequestAsync(new Find(1), ct),
                s_options with { AllowFailures = allowFailures },
                ct));

        // assert
        Assert.NotEmpty(host.Tracker.Snapshot().Failed<Find>());
        var tracking = Assert.IsType<MessageTrackingException>(error);
        Assert.StartsWith("The run failed: Find HandlerFailed at ", tracking.Headline());
        Assert.Contains("InvalidOperationException: catalog offline", tracking.Headline());
        Assert.Contains(" HandlerFailed Find ", tracking.DiagnosticOutput);
        var remote = Assert.IsType<RemoteErrorException>(tracking.InnerException);
        Assert.Equal(
            host.Tracker.Snapshot().Dispatched.First(m => m.Message is Find).MessageId,
            remote.MessageId);
    }

    [Fact]
    public async Task RunAsync_Should_DescribeTheFault_When_NoObservedFailureBelongsToTheRequest()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var fault = new RemoteErrorException("Exception", "stock service faulted", "unseen", null);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => throw new InvalidOperationException("shelf full")),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async bus =>
                {
                    await bus.PublishAsync(new Book(1), ct);
                    await session.WaitForFailedAsync<Book>(cancellationToken: ct);
                    throw fault;
                },
                s_options with { AllowFailures = true },
                ct));
        await session.WaitForSettledAsync<Book>(ct);

        // assert
        var tracking = Assert.IsType<MessageTrackingException>(error);
        Assert.StartsWith(
            "The run failed: RemoteErrorException: Remote error occurred: Exception - "
                + "stock service faulted. ",
            tracking.Headline());
        Assert.DoesNotContain("shelf full", tracking.Headline());
        Assert.Contains("shelf full", tracking.DiagnosticOutput);
        Assert.Same(fault, tracking.InnerException);
    }

    [Fact]
    public async Task RunAsync_Should_RethrowTheActionsException_When_ActionFailsForAnotherReason()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var failure = new InvalidOperationException("the action gave up");
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => throw new InvalidOperationException("shelf full")),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(
                async bus =>
                {
                    await bus.PublishAsync(new Book(1), ct);
                    await session.WaitForFailedAsync<Book>(cancellationToken: ct);
                    throw failure;
                },
                s_options,
                ct));
        await session.WaitForSettledAsync<Book>(ct);

        // assert
        Assert.Same(failure, error);
    }

    [Fact]
    public async Task ContinueAsync_Should_NameUntil_When_AllWorkFinishedAndUntilIsNotSatisfied()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => { }),
            ct);
        var run = await host.RunAsync(bus => bus.PublishAsync(new Book(1), ct), s_options, ct);

        // act
        var error = await Assert.ThrowsAsync<MessageTrackingException>(
            () => run.ContinueAsync(
                () => default,
                new TestRunOptions { Timeout = TimeSpan.FromMilliseconds(1), Until = _ => false },
                ct));

        // assert
        Assert.Equal(
            "The run did not complete within 00:00:00.0010000. All observed work has finished, "
                + "but TestRunOptions.Until is not satisfied.",
            error.Headline());
    }

    [Fact]
    public async Task RunAsync_Should_NameTheAction_When_ActionHasNotReturnedAtTheDeadline()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => { }),
            ct);

        // act
        var error = await Assert.ThrowsAsync<MessageTrackingException>(
            () => host.RunAsync(
                _ => new ValueTask(release.Task),
                new TestRunOptions
                {
                    Timeout = TimeSpan.FromMilliseconds(1),
                    StopTimeout = TimeSpan.Zero
                },
                ct));
        release.TrySetResult();

        // assert
        Assert.Equal(
            "The run did not complete within 00:00:00.0010000. Still in flight:"
                + Environment.NewLine
                + "  (the action itself)"
                + Environment.NewLine,
            error.Headline());
    }

    [Fact]
    public async Task RunAsync_Should_Fail_When_SentCommandHasNoHandler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Book>(_ => { }),
            ct);

        // act
        var error = await Record.ExceptionAsync(
            () => host.RunAsync(bus => bus.SendAsync(new Shelve(1), ct), s_options, ct));

        // assert
        Assert.Equal(
            [new Shelve(1)],
            host.Tracker.Snapshot().Sent<Shelve>().Select(m => m.Message));
        Assert.Equal(
            "The run queued Shelve on "
                + "memory://mocha.testing.tests/q/run-failure-reporting-tests.shelve, and no "
                + "receive endpoint of a tracked host consumes that queue, so nothing will handle "
                + "the message. Register a handler for it on a tracked host, or add the queue "
                + "name 'run-failure-reporting-tests.shelve' to TestRunOptions.ExternalQueues "
                + "when another system consumes the queue.",
            Assert.IsType<MessageTrackingException>(error).Headline());
    }

    public sealed record Book(int Id);

    public sealed record Find(int Id) : IEventRequest<Book>;

    public sealed record Shelve(int Id);
}
