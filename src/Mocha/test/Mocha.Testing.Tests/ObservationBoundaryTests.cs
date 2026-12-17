using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.InMemory;

namespace Mocha.Testing.Tests;

public sealed class ObservationBoundaryTests
{
    [Fact]
    public async Task WaitAsync_Should_ScanAllExistingMessages_When_TimeoutIsZero()
    {
        // arrange
        var probe = new MessageProbe<int>();
        probe.Record(1);
        probe.Record(2);

        // act
        var result = await probe.WaitAsync(i => i == 2, TimeSpan.Zero, TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(2, result);
    }

    [Fact]
    public async Task RequestAsync_Should_RejectNull_When_ResponderReturnsNull()
    {
        // arrange
        var bus = new TestMessageBus().Respond<Find, Found>(_ => null!);

        // act
        var response = bus.RequestAsync(new Find(), TestContext.Current.CancellationToken);

        // assert
        await Assert.ThrowsAsync<InvalidOperationException>(response.AsTask);
        Assert.Single(bus.Requests<Find>());
    }

    [Fact]
    public async Task AddRequestHandler_Should_RejectAmbiguousPeer_When_RealHandlerIsRegistered()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddInMemory()
            .AddRequestHandler<Find, Found>(_ => new Found())
            .AddRequestHandler<RealHandler>();
        await using var provider = services.BuildServiceProvider();

        // act
        var error = Record.Exception(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.IsType<InvalidOperationException>(error);
        Assert.Equal(
            "A handler for Find is already registered. Configure the test responder on an isolated bus.",
            error.Message);
    }

    [Fact]
    public async Task AddEventHandler_Should_EnsureDistinctIdentities_When_TypesShareSimpleName()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .AddInMemory()
            .AddEventHandler<Order.Update>(_ => { })
            .AddEventHandler<Customer.Update>(_ => { })
            .AddRequestHandler<Find, Found>(_ => new Found())
            .AddRequestHandler<Lookup, Found>(_ => new Found());
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var peers = runtime.Consumers.Where(c => c.Name.StartsWith("Test", StringComparison.Ordinal));

        // assert
        Assert.Equal(4, peers.Select(c => c.Urn).Distinct().Count());
    }

    [Fact]
    public async Task TrackAsync_Should_DistinguishRequestAndReply_When_RealResponderAnswers()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await MessageBusFixture.StartAsync(
            b => b.AddRequestHandler<Find, Found>(_ => new Found()), ct);
        await using var session = fixture.Tracker.BeginSession();

        // act
        await fixture.Bus.RequestAsync(new Find(), ct);
        await session.WaitForConsumedAsync<Find>(cancellationToken: ct);
        var messages = session.Snapshot();

        // assert
        Assert.Equal(new Find(), messages.ShouldHaveRequested<Find>());
        Assert.Equal(new Found(), messages.ShouldHaveReplied<Found>());
        Assert.Empty(messages.Sent<Find>());
        Assert.Empty(messages.Published<Found>());
        Assert.NotEmpty(messages.Deliveries(MessageDeliveryKind.TransportSent));
    }

    [Fact]
    public async Task WaitForAsync_Should_RespectEachSession_When_DisposingOneSession()
    {
        // arrange
        var tracker = new MessageTracker();
        var ct = TestContext.Current.CancellationToken;
        await using var second = tracker.BeginSession();
        var first = tracker.BeginSession();
        var cancelled = first.WaitForPublishedAsync<Found>(cancellationToken: ct);
        var stillWaiting = second.WaitForPublishedAsync<Found>(cancellationToken: ct);

        // act
        await first.DisposeAsync();
        var context = new DispatchContext { Message = new Found() };
        context.Headers.SetMessageKind(MessageKind.Publish);
        tracker.ForHost("sales").Dispatch(context).Dispose();

        // assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.Equal(new Found(), await stillWaiting);
        await second.AssertNoneAsync(m => m.Message is Find, TimeSpan.Zero, ct);
        await Assert.ThrowsAsync<MessageTrackingException>(() =>
            second.AssertNoneAsync(m => m.Message is Found, TimeSpan.Zero, ct));
    }

    [Fact]
    public void Since_Should_RejectLostHistory_When_CapacityExceeded()
    {
        // arrange
        var tracker = new MessageTracker(capacity: 1);
        var before = tracker.CreateCheckpoint();
        var dispatch = tracker.ForHost("sales").Dispatch(new DispatchContext { Message = new Found() });
        var after = tracker.CreateCheckpoint();

        // act
        dispatch.Dispose();

        // assert
        Assert.Throws<InvalidOperationException>(() => tracker.Since(before));
        Assert.Single(tracker.Since(after).Dispatched);
        Assert.Throws<ArgumentException>(() => tracker.Since(default));
    }

    [Fact]
    public async Task BeginSession_Should_FilterWaitsAndHistory_When_ScenariosOverlap()
    {
        // arrange
        var tracker = new MessageTracker(5);
        var listener = tracker.ForHost("sales");
        listener.Dispatch(new DispatchContext()).Dispose();
        listener.Dispatch(new DispatchContext()).Dispose();
        await using var first = tracker.BeginSession(filter: m => m.ConversationId == "A");
        await using var second = tracker.BeginSession(filter: m => m.ConversationId == "B");

        // act
        var context = new DispatchContext { Message = new Found(), ConversationId = "B" };
        context.Headers.SetMessageKind(MessageKind.Publish);
        listener.Dispatch(context).Dispose();
        context.ConversationId = "A";
        listener.Dispatch(context).Dispose();
        var match = await first.WaitForPublishedAsync<Found>(
            cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(new Found(), match);
        Assert.Equal("A", Assert.Single(first.Snapshot().Dispatched).ConversationId);
        Assert.Equal("B", Assert.Single(second.Snapshot().Dispatched).ConversationId);
    }

    [Fact]
    public async Task WaitForInactivityAsync_Should_ReturnAfterQuietWindow_When_HistoryIsEmpty()
    {
        // arrange
        var tracker = new MessageTracker();
        await using var session = tracker.BeginSession();

        // act
        await session.WaitForInactivityAsync(TimeSpan.FromMilliseconds(5), TestContext.Current.CancellationToken);

        // assert
        session.Snapshot().ShouldHaveNoMessages();
    }

    public sealed record Find : IEventRequest<Found>;
    public sealed record Lookup : IEventRequest<Found>;
    public sealed record Found;

    public static class Order
    {
        public sealed record Update;
    }

    public static class Customer
    {
        public sealed record Update;
    }

    public sealed class RealHandler : IEventRequestHandler<Find, Found>
    {
        public ValueTask<Found> HandleAsync(Find request, CancellationToken cancellationToken)
            => ValueTask.FromResult(new Found());
    }
}
