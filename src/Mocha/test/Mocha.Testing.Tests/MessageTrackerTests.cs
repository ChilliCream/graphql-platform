using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class MessageTrackerTests
{
    [Fact]
    public async Task WaitForConsumedAsync_Should_KeepAttemptsSeparate_When_FanOutIsBlocked()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var fixture = await SessionHost.StartAsync(b =>
        {
            b.Services.AddSingleton(gate);
            b.AddEventHandler<SlowHandler>().AddEventHandler<FastHandler>();
        }, ct);
        await using var session = fixture.Tracker.BeginSession();
        var slow = session.WaitForConsumedAsync<Ticket, SlowHandler>(cancellationToken: ct);

        // act
        try
        {
            await fixture.Bus.PublishAsync(new Ticket(7), ct);
            await session.WaitForConsumedAsync<Ticket, FastHandler>(cancellationToken: ct);

            // assert
            Assert.False(slow.IsCompleted);
            Assert.Equal(typeof(FastHandler), Assert.Single(session.Snapshot().Consumed).ConsumerType);
        }
        finally
        {
            gate.TrySetResult();
        }

        Assert.Equal(new Ticket(7), await slow);
        var result = session.Snapshot();
        Assert.Equal(2, result.Consumed.Count);
        Assert.Equal(new Ticket(7), result.ShouldHaveConsumed<Ticket, SlowHandler>());
    }

    [Fact]
    public async Task TrackAsync_Should_KeepFailedAttempt_When_RetryPublishesToBatch()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await SessionHost.StartAsync(
            b => b.AddResilience(p => p.On<InvalidOperationException>()
                    .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant))
                .AddConsumer<Forwarder>()
                .AddBatchHandler<Printer>(o => o.MaxBatchSize = 1),
            ct);

        // act
        var result = await fixture.Tracker.TrackAsync(
            () => fixture.Bus.PublishAsync(new Ticket(3), ct),
            session => session.WaitForConsumedAsync<Printed, Printer>(cancellationToken: ct),
            ct);

        // assert
        var failed = Assert.Single(result.Failed<Ticket>());
        var retry = Assert.Single(result.Consumed<Ticket>());
        var batch = Assert.Single(result.Consumed<Printed>());
        Assert.Equal(1, retry.ImmediateRetries);
        Assert.Equal((failed.MessageId, retry.ConversationId), (batch.CausationId, batch.ConversationId));
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_IsolateReaders_When_WaiterIsCancelled()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await SessionHost.StartAsync(
            b => b.AddEventHandler<FastHandler>(),
            ct);
        await using var session = fixture.Tracker.BeginSession();
        using var stop = new CancellationTokenSource();
        var cancelled = session.WaitForConsumedAsync<Ticket>(cancellationToken: stop.Token);
        var pending = session.WaitForConsumedAsync<Ticket>(t => t.Id == 2, cancellationToken: ct);

        // act
        await stop.CancelAsync();
        await fixture.Bus.PublishAsync(new Ticket(1), ct);
        await session.WaitForConsumedAsync<Ticket>(t => t.Id == 1, cancellationToken: ct);
        var checkpoint = fixture.Tracker.CreateCheckpoint();
        await fixture.Bus.PublishAsync(new Ticket(2), ct);

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(new Ticket(2), await pending);
        Assert.Equal(new Ticket(2), fixture.Tracker.Since(checkpoint).ShouldHavePublished<Ticket>());
        Assert.Equal(2, session.Snapshot().Published<Ticket>().Count);
    }

    [Fact]
    public async Task WaitForFailedAsync_Should_CaptureAsynchronousFault_When_TestSubscriberSucceeds()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await SessionHost.StartAsync(
            b => b.AddEventHandler<FastHandler>().AddEventHandler<Ticket>(async _ =>
            {
                await Task.Yield();
                throw new InvalidOperationException("failed");
            }), ct);
        await using var session = fixture.Tracker.BeginSession();

        // act
        await fixture.Bus.PublishAsync(new Ticket(4), ct);
        var failure = await session.WaitForFailedAsync<Ticket>(cancellationToken: ct);
        var success = await session.WaitForConsumedAsync<Ticket, FastHandler>(cancellationToken: ct);

        // assert
        Assert.IsType<InvalidOperationException>(failure.Error);
        Assert.Equal(success, failure.Message);
        Assert.Equal(typeof(FastHandler), Assert.Single(session.Snapshot().Consumed<Ticket>()).ConsumerType);
        Assert.Throws<MessageTrackingException>(() => session.Snapshot().ShouldHaveNoFailures());
    }

    [Fact]
    public void Snapshot_Should_ExcludeUnsuccessfulDispatch_When_DispatchFails()
    {
        // arrange
        var tracker = new MessageTracker();
        var listener = tracker.ForHost("billing");
        var context = new DispatchContext { Message = new Ticket(5) };
        context.Headers.SetMessageKind(MessageKind.Publish);

        // act
        using (listener.Dispatch(context))
        {
            Assert.Empty(tracker.Snapshot().Dispatched);
            listener.DispatchError(context, new InvalidOperationException());
        }

        // assert
        var result = tracker.Snapshot();
        Assert.Empty(result.Dispatched);
        Assert.Equal("billing", Assert.Single(result.Failed).Host);
        Assert.Throws<MessageTrackingException>(() => result.ShouldHavePublished<Ticket>());
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_AllowIndependentObservations_When_HostsShareTracker()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var tracker = new MessageTracker();
        await using var first = Host(tracker, "first");
        await using var second = Host(tracker, "second");
        await using var one = await first.StartMessageBusAsync(ct);
        await using var two = await second.StartMessageBusAsync(ct);
        await using var scopeA = first.CreateAsyncScope();
        await using var scopeB = second.CreateAsyncScope();
        await using var session = tracker.BeginSession();

        // act
        await scopeA.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(new Ticket(1), ct);
        await scopeB.ServiceProvider.GetRequiredService<IMessageBus>().PublishAsync(new Ticket(2), ct);
        var events = await session.WaitForCountAsync(m => m.Stage == MessageStage.Consumed, 2, "tickets", ct);

        // assert
        Assert.Equal(2, events.Count);
        Assert.Equal(new Ticket(2), await session.WaitForConsumedAsync<Ticket>(host: "second", cancellationToken: ct));
        Assert.Equal(new Ticket(1), await session.WaitForConsumedAsync<Ticket>(host: "first", cancellationToken: ct));
        session.Snapshot().ShouldHaveNoFailures();
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_IncludeDiagnostics_When_TimeoutExpires()
    {
        // arrange
        var tracker = new MessageTracker();
        await using var session = tracker.BeginSession(TimeSpan.Zero);
        var listener = tracker.ForHost("orders");
        listener.Dispatch(new DispatchContext { Message = new Ticket(2) }).Dispose();

        // act
        var error = await Assert.ThrowsAsync<MessageTrackingException>(() =>
            session.WaitForConsumedAsync<Ticket>(cancellationToken: TestContext.Current.CancellationToken));

        // assert
        Assert.Equal(session.Snapshot().ToDiagnosticString(), error.DiagnosticOutput);
        Assert.Equal(2, session.Snapshot().Timeline.Count);
    }

    [Fact]
    public async Task ExecuteAsync_Should_SupplyScopedConsumerContext_When_HeadersProvided()
    {
        // arrange
        var input = new MessageInput { Headers = new Dictionary<string, object?> { ["id"] = 7 } };

        // act
        var result = await ConsumerTester.ExecuteAsync<Reader, Ticket>(
            new Ticket(4), input, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Printed(7), result.ShouldHavePublished<Printed>());
        Assert.Equal(new Printed(7), Assert.Single(result.Publications<Printed>()).Message);
    }

    private static ServiceProvider Host(MessageTracker tracker, string name)
        => new ServiceCollection().AddMessageBus().AddInMemory().AddEventHandler<FastHandler>()
            .AddMessageTracking(tracker, name).Services.BuildServiceProvider(validateScopes: true);

    public sealed record Ticket(int Id);
    public sealed record Printed(int Id);

    public sealed class SlowHandler(TaskCompletionSource gate) : IEventHandler<Ticket>
    {
        public async ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
            => await gate.Task.WaitAsync(cancellationToken);
    }

    public sealed class FastHandler : IEventHandler<Ticket>
    {
        public ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }

    public sealed class Reader(IMessageBus bus) : IConsumer<Ticket>
    {
        public ValueTask ConsumeAsync(IConsumeContext<Ticket> context)
            => bus.PublishAsync(new Printed((int)context.Headers.GetValue("id")!), context.CancellationToken);
    }

    public sealed class Forwarder(IMessageBus bus) : IConsumer<Ticket>
    {
        public ValueTask ConsumeAsync(IConsumeContext<Ticket> context)
        {
            var ticket = context.Message;
            if (context.Features.Get<RetryFeature>()?.ImmediateRetryCount == 0)
            {
                throw new InvalidOperationException("retry");
            }

            return bus.PublishAsync(new Printed(ticket.Id), context.CancellationToken);
        }
    }

    public sealed class Printer : IBatchEventHandler<Printed>
    {
        public ValueTask HandleAsync(IMessageBatch<Printed> batch, CancellationToken cancellationToken)
            => ValueTask.CompletedTask;
    }
}
