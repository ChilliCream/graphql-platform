using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Transport.InMemory;
using static Mocha.Testing.Tests.SagaTesterTests;

namespace Mocha.Testing.Tests;

public sealed class SagaStepTests
{
    private static readonly MessageInput s_request = new()
    {
        Kind = MessageKind.Request,
        ResponseAddress = new Uri("queue://test/customer"),
        CorrelationId = "checkout-1"
    };

    [Fact]
    public async Task ReplyToAsync_Should_RetainSnapshotsAndEffects_When_SagaCompletes()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var started = await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var reserve = started.Sends<Reserve>().Single();

        // act
        var finished = await tester.ReplyToAsync(reserve, new Reserved(), ct);

        // assert
        Assert.Equal("Pending", started.State?.State);
        Assert.Equal("Pending", finished.PreviousStateName);
        Assert.Equal("Completed", finished.StateName);
        Assert.True(finished.Removed);
        Assert.Equal("checkout-1", finished.Replies<Receipt>().Single().Options.CorrelationId);
    }

    [Fact]
    public async Task DeliverAsync_Should_SkipMissingHeaderAndIgnoreWrongId_When_ReplyRequiresSagaId()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var input = new MessageInput { Kind = MessageKind.Reply };
        var id = Guid.NewGuid();

        // act
        var missing = await tester.DeliverAsync(new Reserved(), input, ct);
        var unrelated = await tester.DeliverAsync(new Reserved(), input with
        {
            Headers = new Dictionary<string, object?> { [SagaHeaders.SagaId] = id.ToString("D") }
        }, ct);

        // assert
        Assert.Equal(SagaOutcome.NotMatched, missing.Outcome);
        Assert.Equal(SagaOutcome.Ignored, unrelated.Outcome);
        Assert.Equal(id, unrelated.SagaId);
        Assert.Null(unrelated.State);
        Assert.Equal("Pending", tester.State?.State);
    }

    [Fact]
    public async Task DeliverAsync_Should_ReportInvalidCorrelation_When_HeaderIsMalformed()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var malformed = new MessageInput
        {
            Kind = MessageKind.Reply,
            Headers = new Dictionary<string, object?> { [SagaHeaders.SagaId] = "bogus" }
        };

        // act
        var step = await tester.DeliverAsync(new Reserved(), malformed, ct);

        // assert
        Assert.Equal(SagaOutcome.Faulted, step.Outcome);
        Assert.IsType<SagaExecutionException>(step.Error);
        Assert.Equal("Pending", tester.State?.State);
    }

    [Fact]
    public async Task DeliverAsync_Should_RejectWrongDestination_When_MessageTypeMatches()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var input = s_request with { DestinationAddress = new Uri("queue://test/another-saga") };

        // act
        var result = await tester.DeliverAsync(new Checkout(2), input, ct);

        // assert
        Assert.Equal(SagaOutcome.NotMatched, result.Outcome);
        Assert.Empty(result.Messages);
        Assert.Null(tester.State);
    }

    [Fact]
    public async Task DeliverAsync_Should_FaultWithoutAutoCorrelation_When_UnrelatedEventArrives()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new SeatSaga());
        var input = new MessageInput();
        await tester.DeliverAsync(new Begin(), input, ct);

        // act
        var unrelated = await tester.DeliverAsync(new ReserveSeats(false), input, ct);

        // assert
        Assert.IsType<SagaExecutionException>(unrelated.Error);
        Assert.Equal(SagaOutcome.Faulted, unrelated.Outcome);
        Assert.Empty(unrelated.Messages);
        Assert.Equal("Active", tester.State?.State);
    }

    [Fact]
    public async Task DeliverAsync_Should_RollBackNestedValues_When_TransitionFailsThenSucceeds()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new SeatSaga());
        var initial = await tester.DeliverAsync(new Begin(), new MessageInput(), ct);
        var input = new MessageInput
        {
            Headers = new Dictionary<string, object?>
            {
                [SagaHeaders.SagaId] = initial.SagaId!.Value.ToString("D")
            }
        };

        // act
        var failed = await tester.DeliverAsync(new ReserveSeats(true), input, ct);
        var retried = await tester.DeliverAsync(new ReserveSeats(false), input, ct);

        // assert
        Assert.Equal(SagaOutcome.Faulted, failed.Outcome);
        Assert.Equal([1], failed.State!.Seats);
        Assert.Equal([1], initial.State!.Seats);
        Assert.Equal([1, 2], retried.State!.Seats);
        Assert.Equal(3, tester.History.Count);
    }

    [Fact]
    public async Task DeliverAsync_Should_RestoreStateAndScope_When_ConsumerRetries()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var attempts = 0;
        var saga = Saga.Create<SeatState>(s =>
        {
            s.Initially()
                .OnEvent<Begin>()
                .StateFactory(_ => new SeatState())
                .TransitionTo("Active");
            s.During("Active")
                .OnEvent<ReserveSeats>()
                .Then((state, _) => state.Seats.Add(2))
                .Publish((ctx, state) =>
                {
                    if (ctx.Services.GetRequiredService<RequestNumber>().Id == 1)
                    {
                        throw new InvalidOperationException("transient");
                    }

                    return new Accepted(state.Seats.Count);
                })
                .TransitionTo("Done");
            s.Finally("Done");
        });
        await using var tester = SagaTester.Create(saga, configureServices: services =>
        {
            services.AddScoped(_ => new RequestNumber(++attempts));
            services.AddMessageBus().AddResilience(p => p.On<InvalidOperationException>()
                .Retry(1, TimeSpan.FromMilliseconds(1), RetryBackoffType.Constant));
        });
        await tester.ExecuteAsync(new Begin(), ct);

        // act
        var result = await tester.ExecuteAsync(new ReserveSeats(false), ct);

        // assert
        Assert.Equal(2, attempts);
        Assert.Equal([1, 2], result.State!.Seats);
        Assert.Equal(new Accepted(2), tester.ExpectPublishedMessage<Accepted>());
        Assert.Equal(SagaOutcome.Removed, result.Outcome);
        Assert.Same(result, tester.History.Last());
    }

    [Fact]
    public async Task ReplyToAsync_Should_PreserveCorrelationAndCreateScope_When_SagaUsesContext()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var saga = Saga.Create<CheckoutState>(s =>
        {
            s.Initially()
                .OnEvent<Begin>()
                .StateFactory(_ => new CheckoutState())
                .Send((ctx, _) => new Reserve(ctx.Services.GetRequiredService<RequestNumber>().Id))
                .TransitionTo("Active");
            s.During("Active")
                .OnReply<Reserved>()
                .Publish((ctx, _) => new Confirmed(
                    ctx.Services.GetRequiredService<RequestNumber>().Id,
                    ctx.CorrelationId,
                    ctx.CausationId))
                .TransitionTo("Done");
            s.Finally("Done");
        });
        var counter = 0;
        await using var tester = SagaTester.Create(saga,
            configureServices: s => s.AddScoped(_ => new RequestNumber(++counter)));
        var started = await tester.DeliverAsync(new Begin(), new MessageInput(), ct);
        var send = started.Sends<Reserve>().Single();

        // act
        var completed = await tester.ReplyToAsync(send, new Reserved(), ct);

        // assert
        Assert.Equal(new Reserve(1), send.Message);
        Assert.Equal(
            new Confirmed(2, send.Record.CorrelationId, send.Record.MessageId),
            completed.Publications<Confirmed>().Single().Message);
        Assert.Empty(completed.Sends<Reserve>());
    }

    [Fact]
    public async Task ReplyToAsync_Should_IgnoreDuplicate_When_InstanceWasRemoved()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var tester = SagaTester.Create(new CheckoutSaga());
        var start = await tester.DeliverAsync(new Checkout(11), s_request, ct);
        var send = start.Sends<Reserve>().Single();
        await tester.ReplyToAsync(send, new Reserved(), ct);

        // act
        var duplicate = await tester.ReplyToAsync(send, new Reserved(), ct);

        // assert
        Assert.Equal(SagaOutcome.Ignored, duplicate.Outcome);
        Assert.Empty(duplicate.Messages);
        Assert.False(duplicate.Removed);
        Assert.True(tester.IsCompleted);
    }

    [Fact]
    public async Task AdvanceTime_Should_ReleaseDueOperationsInOrder_When_ClockReachesTimeout()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var clock = new SagaTestClock(DateTimeOffset.UnixEpoch);
        await using var tester = SagaTester.Create(new ReminderSaga(), clock);
        await tester.ExecuteAsync(new Begin(), ct);

        // act
        var early = tester.AdvanceTime(TimeSpan.FromSeconds(9));
        var timeout = tester.AdvanceTime(TimeSpan.FromSeconds(1)).Single();
        var expired = await tester.DeliverAsync(timeout, ct);

        // assert
        Assert.Equal([typeof(Accepted), typeof(Reserve)], early.Select(m => m.Message.GetType()));
        Assert.IsType<SagaTimedOutEvent>(timeout.Message);
        Assert.Equal(StateNames.TimedOut, expired.StateName);
        Assert.True(expired.Removed);
        Assert.Empty(tester.AdvanceTime(TimeSpan.Zero));
    }

    [Fact]
    public async Task AdvanceTime_Should_SkipCancellation_When_ReplyArrivesBeforeTimeout()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var clock = new SagaTestClock(DateTimeOffset.UnixEpoch);
        await using var tester = SagaTester.Create(new ReminderSaga(), clock);
        await tester.ExecuteAsync(new Begin(), ct);
        var original = tester.Bus.ScheduledSends<SagaTimedOutEvent>().Single();

        // act
        await tester.ExecuteAsync(new Reserved(), ct);
        var released = tester.AdvanceTime(TimeSpan.FromSeconds(10));
        var late = await tester.DeliverAsync(original.Message, new MessageInput { Kind = MessageKind.Send }, ct);

        // assert
        Assert.Equal([typeof(Accepted), typeof(Reserve)], released.Select(m => m.Message.GetType()));
        Assert.True(tester.Bus.ScheduledSends<SagaTimedOutEvent>().Single().Record.IsCancelled);
        Assert.Equal(SagaOutcome.Ignored, late.Outcome);
        Assert.Empty(late.Messages);
    }

    [Fact]
    public async Task RunAll_Should_AwaitAssertions_When_CallbackIsAsync()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var plan = SagaTester.Create(new CheckoutSaga()).Plan()
            .On(new Checkout(17))
            .ExpectSendMessage<Reserve>(async (_, _) =>
            {
                await Task.Yield();
                throw new InvalidOperationException("assertion failed");
            });

        // act
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => plan.RunAll(ct));

        // assert
        Assert.Equal("assertion failed", error.Message);
    }

    [Fact]
    public async Task RunAll_Should_AwaitAllCallbacksInOrder_When_AssertingOptionsAndEffects()
    {
        // arrange
        var calls = new List<string>();
        var plan = SagaTester.Create(new CheckoutSaga()).Plan()
            .On(new Checkout(17))
            .ExpectSendMessage<Reserve>()
            .ExpectSendOptions(async _ =>
            {
                await Task.Yield();
                calls.Add("send");
            })
            .On(new Reserved())
            .ExpectPublishedMessage<Accepted>(async (_, _) =>
            {
                await Task.Yield();
                calls.Add("publish");
            })
            .ExpectReplyMessage<Receipt>(async (_, _) =>
            {
                await Task.Yield();
                calls.Add("reply");
            });

        // act
        await plan.RunAll(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(["send", "publish", "reply"], calls);
    }

    [Fact]
    public async Task Track_Should_RecordStoreOutcomes_When_DeliveringToARealSaga()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await MessageBusFixture.StartAsync(builder =>
        {
            builder.Services.AddInMemorySagas();
            builder.AddSaga<SeatSaga>();
        }, ct);
        await using var session = fixture.Tracker.BeginSession();

        // act
        await fixture.Bus.PublishAsync(new Begin(), ct);
        var first = await WaitForOutcomeAsync(SagaOutcome.Saved);
        var options = new PublishOptions
        {
            Headers = new Dictionary<string, object?>
            {
                [SagaHeaders.SagaId] = first.SagaId!.Value.ToString("D")
            }
        };
        await fixture.Bus.PublishAsync(new ReserveSeats(false), options, ct);
        var finished = await WaitForOutcomeAsync(SagaOutcome.Removed);
        await fixture.Bus.PublishAsync(new ReserveSeats(false), options, ct);
        var duplicate = await WaitForOutcomeAsync(SagaOutcome.Ignored);

        // assert
        Assert.Equal("Active", first.State);
        Assert.Equal("Active", finished.PreviousState);
        Assert.Equal("Done", finished.State);
        Assert.Equal(first.SagaId, finished.SagaId);
        Assert.Equal(first.SagaId, duplicate.SagaId);

        async Task<SagaExecutionResult> WaitForOutcomeAsync(SagaOutcome outcome)
        {
            var observation = await session.WaitForAsync(
                m => m.Stage == MessageStage.Consumed
                    && m.ConsumerType == typeof(SeatSaga)
                    && m.Saga?.Outcome == outcome,
                $"seat saga {outcome}",
                ct);
            return observation.Saga!.Value;
        }
    }

    [Fact]
    public async Task AddSaga_Should_RegisterBothConcreteTypes_When_FactoriesShareDeclaredBaseType()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddInMemorySagas().AddMessageBus().AddInMemory()
            .AddSaga<Saga<CheckoutState>>(() => new CheckoutSaga())
            .AddSaga<Saga<CheckoutState>>(() => new ReminderSaga());
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetRequiredService<IMessagingRuntime>();

        // assert
        Assert.Equal(
            [typeof(CheckoutSaga), typeof(ReminderSaga)],
            runtime.Consumers.OfType<SagaConsumer>()
                .Select(c => c.Saga.GetType())
                .OrderBy(t => t.Name, StringComparer.Ordinal));
    }

    [Fact]
    public async Task AddSaga_Should_ReportConflict_When_FactoriesReturnSameConcreteType()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddInMemorySagas().AddMessageBus().AddInMemory()
            .AddSaga<Saga<CheckoutState>>(() => new CheckoutSaga())
            .AddSaga(() => new CheckoutSaga());
        await using var provider = services.BuildServiceProvider();

        // act
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            $"More than one registration produced the saga type '{typeof(CheckoutSaga).FullName}'.",
            error.Message);
    }

    public sealed record Begin;

    public sealed record ReserveSeats(bool Fail);

    public sealed record RequestNumber(int Id);

    public sealed record Confirmed(int Number, string? CorrelationId, string? CausationId);

    public sealed class SeatState : SagaStateBase
    {
        public List<int> Seats { get; init; } = [1];
    }

    public sealed class SeatSaga : Saga<SeatState>
    {
        protected override void Configure(ISagaDescriptor<SeatState> descriptor)
        {
            descriptor.Initially()
                .OnEvent<Begin>()
                .StateFactory(_ => new SeatState())
                .TransitionTo("Active");
            descriptor.During("Active")
                .OnEvent<ReserveSeats>()
                .Then((s, m) =>
                {
                    s.Seats.Add(2);
                    if (m.Fail)
                    {
                        throw new InvalidOperationException("Seat unavailable.");
                    }
                })
                .TransitionTo("Done");
            descriptor.Finally("Done");
        }
    }

    public sealed class ReminderSaga : Saga<CheckoutState>
    {
        protected override void Configure(ISagaDescriptor<CheckoutState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromSeconds(10));
            descriptor.Initially()
                .OnEvent<Begin>()
                .StateFactory(_ => new CheckoutState())
                .ScheduledPublish(TimeSpan.FromSeconds(5), _ => new Accepted(1))
                .ScheduledSend(TimeSpan.FromSeconds(5), _ => new Reserve(1))
                .TransitionTo("Active");
            descriptor.During("Active").OnReply<Reserved>().TransitionTo("Done");
            descriptor.During("Active").OnTimeout().TransitionTo(StateNames.TimedOut);
            descriptor.Finally("Done");
        }
    }
}
