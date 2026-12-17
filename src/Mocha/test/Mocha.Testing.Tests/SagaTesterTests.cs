using Mocha.Events;
using Mocha.Sagas;

namespace Mocha.Testing.Tests;

public sealed class SagaTesterTests
{
    [Fact]
    public async Task ExecuteAsync_Should_UseConsumerPipeline_When_HandlingRequest()
    {
        // arrange
        await using var tester = SagaTester.Create(new CheckoutSaga());

        // act
        await tester.ExecuteAsync(new Checkout(23), TestContext.Current.CancellationToken);

        // assert
        var state = tester.ExpectState("Pending");
        var reserve = tester.ExpectSentMessage<Reserve>();
        var options = tester.ExpectSendOptions(reserve);
        Assert.Equal(23, state.OrderId);
        Assert.Equal(new Reserve(state.OrderId), reserve);
        Assert.Equal(state.Id.ToString("D"), options.Headers!["saga-id"]);
        Assert.Equal(options.ReplyEndpoint, options.FaultEndpoint);
        Assert.False(tester.IsCompleted);
    }

    [Fact]
    public async Task RunAll_Should_CheckTerminalStateAndMessages_When_ReplyReceived()
    {
        // arrange
        var plan = SagaTester.Create(new CheckoutSaga()).Plan();

        // act
        await plan
            .On(new Checkout(11))
            .WithDefaultMetadata()
            .ExpectSendMessage<Reserve>((state, sent) => Assert.Equal(state.OrderId, sent.OrderId))
            .ExpectSendOptions(options => Assert.Null(options.ScheduledTime))
            .On(new Reserved())
            // assert
            .ExpectState("Completed")
            .ExpectCompletion()
            .ExpectPublishedMessage<Accepted>((_, e) => Assert.Equal(11, e.OrderId))
            .ExpectReplyMessage<Receipt>((_, r) => Assert.True(r.Succeeded))
            .RunAll(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_CaptureImmediateCompletion_When_FirstEventIsTerminal()
    {
        // arrange
        var saga = Saga.Create<CheckoutState>(s =>
        {
            s.Initially()
                .OnEvent<Accepted>()
                .StateFactory(m => new CheckoutState { OrderId = m.OrderId })
                .TransitionTo("Completed");
            s.Finally("Completed");
        });
        await using var tester = SagaTester.Create(saga);

        // act
        await tester.ExecuteAsync(new Accepted(27), TestContext.Current.CancellationToken);

        // assert
        tester.ExpectCompleted();
        Assert.Equal(27, tester.ExpectState("Completed").OrderId);
    }

    [Fact]
    public async Task ExpectSentMessage_Should_RejectMessagesFromEarlierSteps_When_NoNewSend()
    {
        // arrange
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var ct = TestContext.Current.CancellationToken;
        await tester.ExecuteAsync(new Checkout(7), ct);
        await tester.ExecuteAsync(new Reserved(), ct);

        // act
        var error = Assert.Throws<InvalidOperationException>(tester.ExpectSentMessage<Reserve>);

        // assert
        Assert.Equal("Expected one Send of Reserve in the last saga step, found 0.", error.Message);
        Assert.Equal(new Reserve(7), Assert.Single(tester.Bus.Sent));
    }

    [Fact]
    public async Task ExpectSendOptions_Should_FindRecordedOptions_When_MessageIsAValueType()
    {
        // arrange
        var saga = Saga.Create<CheckoutState>(s =>
        {
            s.Initially()
                .OnEvent<Accepted>()
                .StateFactory(m => new CheckoutState { OrderId = m.OrderId })
                .Send(state => new Ship(state.OrderId))
                .TransitionTo("Completed");
            s.Finally("Completed");
        });
        await using var tester = SagaTester.Create(saga);
        await tester.ExecuteAsync(new Accepted(12), TestContext.Current.CancellationToken);
        var command = tester.ExpectSentMessage<Ship>();

        // act
        var options = tester.ExpectSendOptions(command);

        // assert
        Assert.Equal(new Ship(12), command);
        Assert.Equal(tester.State!.Id.ToString("D"), options.Headers!["saga-id"]);
    }

    [Fact]
    public async Task RunAll_Should_CorrelateWithSeededInstance_When_FaultReceived()
    {
        // arrange
        var plan = SagaTester.Create(new CheckoutSaga()).Plan()
            .WithState(new CheckoutState { State = "Pending", OrderId = 24 })
            .WithDefaultMetadata();

        // act
        await plan
            .On(new NotAcknowledgedEvent(null, null, "error", null))
            // assert
            .ExpectState("Failed")
            .ExpectCompletion()
            .ExpectReplyMessage<Receipt>((_, r) => Assert.False(r.Succeeded))
            .RunAll(TestContext.Current.CancellationToken);
    }

    public sealed record Checkout(int OrderId) : IEventRequest<Receipt>;

    public sealed record Reserve(int OrderId) : IEventRequest<Reserved>;

    public sealed record Reserved;

    public sealed record Accepted(int OrderId);

    public readonly record struct Ship(int OrderId);

    public sealed record Receipt(bool Succeeded);

    public sealed class CheckoutState : SagaStateBase
    {
        public int OrderId { get; init; }
    }

    public sealed class CheckoutSaga : Saga<CheckoutState>
    {
        protected override void Configure(ISagaDescriptor<CheckoutState> descriptor)
        {
            descriptor.Initially()
                .OnRequest<Checkout>()
                .StateFactory(m => new CheckoutState { OrderId = m.OrderId })
                .Send(s => new Reserve(s.OrderId))
                .TransitionTo("Pending");
            descriptor.During("Pending")
                .OnAnyReply()
                .Publish(s => new Accepted(s.OrderId))
                .TransitionTo("Completed");
            descriptor.During("Pending").OnFault().TransitionTo("Failed");
            descriptor.Finally("Completed").Respond(_ => new Receipt(true));
            descriptor.Finally("Failed").Respond(_ => new Receipt(false));
        }
    }
}
