namespace Mocha.Testing.Tests;

public sealed class ConsumerOutcomeTests
{
    private static readonly TimeSpan s_deadline = TimeSpan.FromMinutes(1);
    private static readonly TestRunOptions s_options = new() { Timeout = s_deadline };

    [Fact]
    public async Task WaitForConsumedAsync_Should_Fail_When_OuterMiddlewareFailedAfterTheHandler()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartWithFailingAuditAsync(ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Book(42), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var wait = await Record.ExceptionAsync(
            () => session.WaitForConsumedAsync<Book, Librarian>(cancellationToken: ct));

        // assert
        Assert.Empty(run.Consumed);
        Assert.Equal(["audit failed"], run.Failed.Select(m => m.Error?.Message));
        Assert.Empty(session.Snapshot().Consumed);
        var aborted = Assert.IsType<MessageTrackingException>(wait);
        Assert.Equal("audit failed", aborted.InnerException?.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task WaitForConsumedAsync_Should_StayPending_When_OuterMiddlewareHasNotReturned(bool fails)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var handled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var host = await StartWithAuditAsync(
            async () =>
            {
                handled.TrySetResult();
                await release.Task;
                if (fails)
                {
                    throw new InvalidOperationException("audit failed");
                }
            },
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        var running = host.RunAsync(
            bus => bus.PublishAsync(new Book(42), ct),
            s_options with { AllowFailures = true },
            ct);
        await handled.Task.WaitAsync(s_deadline, ct);

        // act
        var wait = session.WaitForConsumedAsync<Book, Librarian>(cancellationToken: ct);
        var completedWhileOpen = wait.IsCompleted;
        var consumedWhileOpen = session.Snapshot().Consumed;
        var handledWhileOpen = session.Snapshot().Deliveries(MessageDeliveryKind.HandlerSucceeded);
        release.TrySetResult();
        var error = await Record.ExceptionAsync(() => wait);
        var run = await running;

        // assert
        Assert.False(completedWhileOpen);
        Assert.Empty(consumedWhileOpen);
        Assert.Single(handledWhileOpen);
        if (fails)
        {
            Assert.IsType<MessageTrackingException>(error);
            Assert.Empty(session.Snapshot().Consumed);
            Assert.Empty(run.Consumed);
        }
        else
        {
            Assert.Null(error);
            Assert.Equal([new Book(42)], session.Snapshot().Consumed.Select(m => m.Message));
            Assert.Equal([new Book(42)], run.Consumed.Select(m => m.Message));
        }
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_ReturnRetriedAttempt_When_OuterMiddlewareFailedOnce()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var audits = 0;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant))
                .AddEventHandler<Librarian>()
                .UseConsume(
                    new ConsumerMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            await next(context);
                            if (Interlocked.Increment(ref audits) == 1)
                            {
                                throw new InvalidOperationException("audit failed");
                            }
                        },
                        "Audit"),
                    before: "Instrumentation"),
            ct);
        await using var session = host.Tracker.BeginSession(s_deadline);
        var run = await host.RunAsync(
            bus => bus.PublishAsync(new Book(42), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var consumed = await session.WaitForConsumedAsync<Book, Librarian>(cancellationToken: ct);
        var observed = session.Snapshot();

        // assert
        Assert.Equal(new Book(42), consumed);
        Assert.Equal(2, observed.Timeline.Count(m => m.Stage == MessageStage.Consumed));
        Assert.Equal(1, Assert.Single(observed.Consumed).ImmediateRetries);
        Assert.Equal(1, Assert.Single(run.Consumed).ImmediateRetries);
        Assert.Equal(["audit failed"], run.Failed.Select(m => m.Error?.Message));
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_Fail_When_SessionFilterHidesTheFailure()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await StartWithFailingAuditAsync(ct);
        await using var session = host.Tracker.BeginSession(
            s_deadline,
            m => m.Stage == MessageStage.Consumed);
        await host.RunAsync(
            bus => bus.PublishAsync(new Book(42), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var wait = await Record.ExceptionAsync(
            () => session.WaitForConsumedAsync<Book, Librarian>(cancellationToken: ct));
        var observed = session.Snapshot();

        // assert
        Assert.IsType<MessageTrackingException>(wait);
        Assert.Equal([MessageStage.Consumed], observed.Timeline.Select(m => m.Stage));
        Assert.Empty(observed.Consumed);
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_Return_When_SessionFilterHidesTheReceive()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Librarian>(),
            ct);
        await using var session = host.Tracker.BeginSession(
            s_deadline,
            m => m.Stage == MessageStage.Consumed);
        await host.RunAsync(bus => bus.PublishAsync(new Book(42), ct), s_options, ct);

        // act
        var consumed = await session.WaitForConsumedAsync<Book, Librarian>(cancellationToken: ct);
        var observed = session.Snapshot();

        // assert
        Assert.Equal(new Book(42), consumed);
        Assert.Equal([MessageStage.Consumed], observed.Timeline.Select(m => m.Stage));
        Assert.Equal([new Book(42)], observed.Consumed.Select(m => m.Message));
    }

    [Fact]
    public async Task Consumed_Should_KeepEarlierSuccess_When_LaterMessageWithTheSameIdFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var host = await InMemoryTestHost.StartAsync(
            b => b.AddEventHandler<Strict>()
                .UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            context.MessageId = "fixed-wire-id";
                            return next(context);
                        },
                        "Ids"),
                    before: "Instrumentation"),
            ct);
        var succeeded = await host.RunAsync(
            bus => bus.PublishAsync(new Book(1), ct),
            s_options,
            ct);
        var failed = await host.RunAsync(
            bus => bus.PublishAsync(new Book(2), ct),
            s_options with { AllowFailures = true },
            ct);

        // act
        var all = host.Tracker.Snapshot();

        // assert
        Assert.Equal([new Book(1)], succeeded.Consumed.Select(m => m.Message));
        Assert.Empty(failed.Consumed);
        Assert.Equal(["book 2 rejected"], failed.Failed.Select(m => m.Error?.Message));
        Assert.Equal([new Book(1)], all.Consumed.Select(m => m.Message));
    }

    private static Task<InMemoryTestHost> StartWithFailingAuditAsync(CancellationToken ct)
        => StartWithAuditAsync(() => throw new InvalidOperationException("audit failed"), ct);

    private static Task<InMemoryTestHost> StartWithAuditAsync(Func<Task> audit, CancellationToken ct)
        => InMemoryTestHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>().Discard())
                .AddEventHandler<Librarian>()
                .UseConsume(
                    new ConsumerMiddlewareConfiguration(
                        (_, next) => async context =>
                        {
                            await next(context);
                            await audit();
                        },
                        "Audit"),
                    before: "Instrumentation"),
            ct);

    public sealed record Book(int Id);

    public sealed class Librarian : IEventHandler<Book>
    {
        public ValueTask HandleAsync(Book message, CancellationToken cancellationToken) => default;
    }

    public sealed class Strict : IEventHandler<Book>
    {
        public ValueTask HandleAsync(Book message, CancellationToken cancellationToken)
            => message.Id == 2 ? throw new InvalidOperationException("book 2 rejected") : default;
    }
}
