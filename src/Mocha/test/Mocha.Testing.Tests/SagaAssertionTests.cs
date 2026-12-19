using Mocha.Sagas;
using static Mocha.Testing.Tests.SagaTesterTests;

namespace Mocha.Testing.Tests;

public sealed class SagaAssertionTests
{
    private static readonly MessageInput s_request = new()
    {
        Kind = MessageKind.Request,
        ResponseAddress = new Uri("queue://test/customer"),
        CorrelationId = "checkout-1"
    };

    [Fact]
    public async Task RequireHandled_Should_Throw_When_ReplyMatchesNoInstance()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var dropped = await tester.DeliverAsync(
            new Reserved(),
            new MessageInput { Kind = MessageKind.Reply },
            ct);

        // act
        var error = Assert.Throws<SagaAssertionException>(dropped.RequireHandled);

        // assert
        Assert.Equal(
            "Expected the saga to handle the message, found outcome 'NotMatched' "
                + "in state '<none>'.",
            error.Message);
        Assert.Equal(SagaOutcome.NotMatched, dropped.Outcome);
        Assert.Same(dropped, dropped.RequireSuccess());
        Assert.Equal("Pending", tester.ExpectState("Pending").State);
    }

    [Fact]
    public async Task RequireHandled_Should_Throw_When_SagaIgnoresTheMessage()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var started = await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var reserve = Assert.Single(started.Sends<Reserve>());
        await tester.ReplyToAsync(reserve, new Reserved(), ct);
        var duplicate = await tester.ReplyToAsync(reserve, new Reserved(), ct);

        // act
        var error = Assert.Throws<SagaAssertionException>(duplicate.RequireHandled);

        // assert
        Assert.Equal(
            "Expected the saga to handle the message, found outcome 'Ignored' "
                + "in state '<none>'.",
            error.Message);
        Assert.Same(duplicate, duplicate.RequireSuccess());
    }

    [Fact]
    public async Task RequireHandled_Should_ReturnTheStep_When_SagaSavesTheState()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var started = await tester.DeliverAsync(new Checkout(11), s_request, ct);

        // act
        var handled = started.RequireHandled();

        // assert
        Assert.Same(started, handled);
        Assert.Equal(SagaOutcome.Saved, handled.Outcome);
    }

    [Fact]
    public async Task RequireHandled_Should_ReturnTheStep_When_SagaRemovesTheState()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var started = await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var reserve = Assert.Single(started.Sends<Reserve>());
        var completed = await tester.ReplyToAsync(reserve, new Reserved(), ct);

        // act
        var handled = completed.RequireHandled();

        // assert
        Assert.Same(completed, handled);
        Assert.Equal(SagaOutcome.Removed, handled.Outcome);
    }

    [Fact]
    public async Task RequireHandled_Should_RethrowTheSagasException_When_TransitionThrows()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new BrokenSaga());
        var failed = await tester.DeliverAsync(new Checkout(11), s_request, ct);

        // act
        var error = Assert.Throws<InvalidOperationException>(failed.RequireHandled);

        // assert
        Assert.Equal("broken saga", error.Message);
        Assert.Same(failed.Error, error);
    }

    [Fact]
    public void RequireHandled_Should_ReportTheFault_When_StepFaultedWithoutException()
    {
        // arrange
        var step = new SagaStepResult<SagaStateBase>(
            Guid.NewGuid(),
            SagaOutcome.Faulted,
            null,
            null,
            [],
            null);

        // act
        var error = Assert.Throws<SagaAssertionException>(step.RequireHandled);

        // assert
        Assert.Equal(
            "The saga step faulted without an exception in state '<none>'.",
            error.Message);
    }

    [Fact]
    public async Task ExpectState_Should_ThrowSagaAssertionException_When_StateDiffers()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.ExecuteAsync(new Checkout(11), ct);

        // act
        var error = Assert.Throws<SagaAssertionException>(() => tester.ExpectState("Completed"));

        // assert
        Assert.Equal("Expected saga state 'Completed', found 'Pending'.", error.Message);
    }

    [Fact]
    public async Task ExpectState_Should_RethrowTheSagasException_When_LastStepFaulted()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new BrokenSaga());
        var failed = await tester.DeliverAsync(new Checkout(11), s_request, ct);

        // act
        var error = Assert.Throws<InvalidOperationException>(() => tester.ExpectState("Pending"));

        // assert
        Assert.Same(failed.Error, error);
    }

    [Fact]
    public async Task ExpectCompleted_Should_ThrowSagaAssertionException_When_SagaIsActive()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.ExecuteAsync(new Checkout(11), ct);

        // act
        var error = Assert.Throws<SagaAssertionException>(tester.ExpectCompleted);

        // assert
        Assert.Equal("Expected a completed saga, found state 'Pending'.", error.Message);
    }

    [Fact]
    public async Task ExpectSendOptions_Should_ThrowSagaAssertionException_When_MessageWasNotSent()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.ExecuteAsync(new Checkout(11), ct);

        // act
        var error = Assert.Throws<SagaAssertionException>(
            () => tester.ExpectSendOptions(new Reserve(11)));

        // assert
        Assert.Equal("Expected one Send of Reserve in the last saga step, found 0.", error.Message);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ThrowInvalidOperationException_When_SagaHasCompleted()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var started = await tester.ExecuteAsync(new Checkout(11), ct);
        var reserve = Assert.Single(started.Sends<Reserve>());
        await tester.ReplyToAsync(reserve, new Reserved(), ct);

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => tester.ExecuteAsync(new Reserved(), ct));

        // assert
        Assert.Equal(
            "The saga has completed. Use a new tester for another instance.",
            error.Message);
    }

    [Fact]
    public async Task SetState_Should_ThrowInvalidOperationException_When_SagaHasStarted()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.ExecuteAsync(new Checkout(11), ct);

        // act
        var error = Assert.Throws<InvalidOperationException>(
            () => tester.SetState(new CheckoutState { OrderId = 12 }));

        // assert
        Assert.Equal("A state can only be seeded before the first step.", error.Message);
    }

    public sealed class BrokenSaga : Saga<CheckoutState>
    {
        protected override void Configure(ISagaDescriptor<CheckoutState> descriptor)
        {
            descriptor.Initially()
                .OnRequest<Checkout>()
                .StateFactory(m => new CheckoutState { OrderId = m.OrderId })
                .Then((_, _) => throw new InvalidOperationException("broken saga"))
                .TransitionTo("Pending");
            descriptor.During("Pending").OnAnyReply().TransitionTo("Completed");
            descriptor.Finally("Completed");
        }
    }
}
