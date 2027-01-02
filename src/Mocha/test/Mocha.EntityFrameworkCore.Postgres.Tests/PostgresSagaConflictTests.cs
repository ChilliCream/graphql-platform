using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Inbox;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Sagas;
using Mocha.Scheduling;
using Mocha.TestHelpers;
using Mocha.Testing;
using Mocha.Transport.InMemory;
using Mocha.Transport.Postgres;
using static Mocha.MessageDeliveryKind;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

/// <summary>
/// Tests saga steps that conflict with another writer of the state, without a resilience policy
/// unless the test adds one.
/// </summary>
public sealed class PostgresSagaConflictTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static readonly Guid s_sagaId = new("0199c000-0000-7000-8000-000000000002");

    // The stored scheduler picks a due message by the clock of the database, which a fake clock
    // does not move. A clock far ahead keeps its messages from being due there.
    private static readonly DateTimeOffset s_farFuture = new(2100, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_CompleteAndPublishOnce_When_TwoRepliesOverlap(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction,
            useOutbox: useTransaction);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        // Both first steps publish, and the one of the conflicted run must not leave.
        var states = await CountSagaStatesAsync(provider);
        Assert.Equal(
            (1, 1, 0, 0, 0),
            (
                harness.Published<OneDone>().Count,
                harness.Published<ParallelDone>().Count,
                harness.Failed().Count,
                harness.DeadLettered().Count,
                states
            ));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_PublishTheFinalEventOnce_When_TwoOverlappingStepsEndIt(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        var replies = new Overlap();
        var firstReply = new AttemptEnd(typeof(FirstDone));
        await using var provider = await StartAsync(
            store,
            useTransaction,
            useOutbox: useTransaction,
            configure: bus => bus
                .AddDiagnosticEventListener(firstReply)
                .AddSaga(() => new RacingSaga(replies, firstReply)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartRacing(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var states = await CountSagaStatesAsync(provider);
        Assert.Equal(
            (1, 0, 0, 0),
            (
                harness.Published<RaceEnded>().Count,
                harness.Failed().Count,
                harness.DeadLettered().Count,
                states
            ));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_EndOnTheNewState_When_TheOtherReplyChangedItUnderTheEndingStep(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        var replies = new Overlap();
        var secondReply = new AttemptEnd(typeof(SecondDone));
        await using var provider = await StartAsync(
            store,
            useTransaction,
            useOutbox: useTransaction,
            configure: bus => bus
                .AddDiagnosticEventListener(secondReply)
                .AddSaga(() => new OvertakenSaga(replies, secondReply)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartOvertaken(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var states = await CountSagaStatesAsync(provider);
        Assert.Equal(
            (0, 1, 0, 0),
            (
                harness.Published<EndedAlone>().Count,
                harness.Published<EndedAfterBoth>().Count,
                harness.Failed().Count,
                states
            ));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_KeepItsTimeout_When_TheRepeatOfAnEndingStepDoesNotEndIt(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        var replies = new Overlap();
        var secondReply = new AttemptEnd(typeof(SecondDone));
        await using var provider = await StartAsync(
            store,
            useTransaction,
            useOutbox: useTransaction,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus
                    .AddDiagnosticEventListener(secondReply)
                    .AddSaga(() => new DeadlineSaga(replies, secondReply));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartDeadline(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        var states = await CountSagaStatesAsync(provider);
        Assert.Equal(
            (1, 0, 0),
            (harness.Published<Expired>().Count, harness.Failed().Count, states));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_CancelItsTimeout_When_TheCreatingStepFails(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga(() => new RefusingSaga());
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartRefusing(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Single(harness.DeadLettered<StartRefusing>());
        Assert.Single(harness.Scheduled<SagaTimedOutEvent>());
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_CancelItsTimeout_When_ALaterFailureRollsTheCreationBack(
        StoreKind store)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction: true,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga(() => new WaitingSaga());
                // Runs in the transaction of the attempt, around the saga step.
                bus.ConfigureMessageBus(h => h.UseConsume(FailAfter<StartWaiting>()));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartWaiting(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Single(harness.DeadLettered<StartWaiting>());
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_CancelItsTimeout_When_TheEndingStepIsCommitted(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga(() => new WaitingSaga());
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new StartWaiting(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // act
        await PublishAsync(provider, new Finish(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_KeepItsTimeout_When_ALaterFailureRollsTheEndingStepBack(
        StoreKind store)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction: true,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga(() => new WaitingSaga());
                // Runs in the transaction of the attempt, around the saga step.
                bus.ConfigureMessageBus(h => h.UseConsume(FailAfter<Finish>()));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new StartWaiting(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // act
        await PublishAsync(provider, new Finish(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        var kept = await CountSagaStatesAsync(provider);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Equal(1, kept);
        Assert.Single(harness.DeadLettered<Finish>());
        Assert.Single(harness.Published<Expired>());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_KeepItsStoredTimeout_When_ALaterFailureRollsTheEndingStepBack(
        StoreKind store)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction: true,
            storedScheduler: true,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(s_farFuture));
                bus.AddSaga(() => new WaitingSaga());
                // Runs in the transaction of the attempt, around the saga step.
                bus.ConfigureMessageBus(h => h.UseConsume(FailAfter<Finish>()));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new StartWaiting(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // act
        await PublishAsync(provider, new Finish(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        var kept = (
            await CountSagaStatesAsync(provider),
            await CountScheduledMessagesAsync(provider));
        await MakeScheduledMessagesDueAsync(provider);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Equal((1, 1), kept);
        Assert.Single(harness.Failed<Finish>());
        Assert.Single(harness.Published<Expired>());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_LeaveNoScheduledMessage_When_TheEndingStepIsCommitted(
        StoreKind store)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction: true,
            storedScheduler: true,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider(s_farFuture));
                bus.AddSaga(() => new WaitingSaga());
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new StartWaiting(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        var scheduled = await CountScheduledMessagesAsync(provider);

        // act
        await PublishAsync(provider, new Finish(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(1, scheduled);
        Assert.Equal(0, await CountScheduledMessagesAsync(provider));
        Assert.Equal(0, await CountSagaStatesAsync(provider));
        harness.Verify();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saga_Should_KeepItsTimeout_When_TheAttemptFailsAfterTheCreationIsCommitted(
        bool useTransaction)
    {
        // arrange
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga(() => new WaitingSaga());
                // Runs around the transaction of the attempt.
                bus.ConfigureMessageBus(
                    h => h.UseConsume(FailAfter<StartWaiting>(), after: "Retry"));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartWaiting(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Single(harness.DeadLettered<StartWaiting>());
        Assert.Single(harness.Published<Expired>());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_RepeatTheSameAttempt_When_ItsStepConflicts(StoreKind store)
    {
        // arrange
        var runs = new Runs();
        await using var provider = await StartAsync(
            store,
            useTransaction: false,
            configure: bus => bus.AddDiagnosticEventListener(runs));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var conflict = Assert.Single(runs.All, r => r.Kind == SagaConflict);
        Assert.IsType<DbUpdateConcurrencyException>(conflict.Exception);
        Assert.Equal(
            [
                (AttemptStarted, 1, 0),
                (SagaConflict, 1, 0),
                (AttemptStarted, 1, 0),
                (AttemptSucceeded, 1, 0)
            ],
            runs.All
                .Where(r => r.MessageId == conflict.MessageId)
                .Select(r => (r.Kind, r.Attempt, r.ImmediateRetries)));
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_SendTheOutboxMessagesOfTheRepeatOnly_When_ItsStepConflicts(
        StoreKind store)
    {
        // arrange
        var rollbacks = new Rollbacks();
        await using var provider = await StartAsync(
            store,
            useTransaction: true,
            useOutbox: true,
            configure: bus =>
            {
                bus.AddDiagnosticEventListener(rollbacks);
                // Runs in the transaction of the attempt, around the saga step.
                bus.ConfigureMessageBus(
                    h => h.UseConsume(
                        new ConsumerMiddlewareConfiguration(
                            (_, next) => async context =>
                            {
                                if (context.MessageType?.RuntimeType == typeof(FirstDone)
                                    || context.MessageType?.RuntimeType == typeof(SecondDone))
                                {
                                    await context.Services
                                        .GetRequiredService<IMessageBus>()
                                        .PublishAsync(new ReplySeen(), context.CancellationToken);
                                }

                                await next(context);
                            },
                            "PublishReplySeen")));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        // One staged message of the conflicted run is rolled back, and each reply sends one.
        Assert.Equal(1, rollbacks.Count);
        Assert.Equal(2, harness.Published<ReplySeen>().Count);
        Assert.Single(harness.Published<ParallelDone>());
        harness.Verify();
    }

    [Theory]
    [InlineData(0, 11)]
    [InlineData(1, 22)]
    public async Task Saga_Should_UseTheExceptionPolicy_When_EveryRepeatConflicts(
        int retries,
        int expectedSaves)
    {
        // arrange
        var runs = new Runs();
        var conflicting = new FailingStore(_ => new StaleStateException());
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            sagaStore: conflicting,
            configure: bus =>
            {
                bus.AddDiagnosticEventListener(runs);
                if (retries > 0)
                {
                    bus.AddResilience(
                        policy => policy
                            .Default()
                            .Retry(retries, TimeSpan.Zero, RetryBackoffType.Constant));
                }
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new Confirm(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var repeated = Enumerable
            .Repeat<MessageDeliveryKind[]>([AttemptStarted, SagaConflict], 10)
            .SelectMany(run => run)
            .Concat([AttemptStarted, AttemptFailed])
            .ToArray();
        Assert.Equal(
            Enumerable
                .Range(1, retries + 1)
                .SelectMany(attempt => repeated.Select(kind => (kind, (int?)attempt))),
            runs.All.Select(r => (r.Kind, r.Attempt)));
        Assert.Equal(expectedSaves, conflicting.Saves);
        var dead = Assert.Single(harness.DeadLettered<Confirm>());
        Assert.IsType<StaleStateException>(dead.Exception);
    }

    [Fact]
    public async Task Saga_Should_FailTheAttempt_When_TheRepeatFailsWithoutAConflict()
    {
        // arrange
        var runs = new Runs();
        var failing = new FailingStore(
            save => save == 1 ? new StaleStateException() : new InvalidOperationException());
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            sagaStore: failing,
            configure: bus => bus.AddDiagnosticEventListener(runs));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new Confirm(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            [AttemptStarted, SagaConflict, AttemptStarted, AttemptFailed],
            runs.All.Select(r => r.Kind));
        var dead = Assert.Single(harness.DeadLettered<Confirm>());
        Assert.IsType<InvalidOperationException>(dead.Exception);
    }

    [Fact]
    public async Task Saga_Should_StopRepeating_When_TheDeliveryIsCancelled()
    {
        // arrange
        var runs = new Runs();
        using var cancellation = new CancellationTokenSource();
        var conflicting = new FailingStore(
            save =>
            {
                if (save == 3)
                {
                    cancellation.Cancel();
                }

                return new StaleStateException();
            });
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            sagaStore: conflicting,
            configure: bus =>
            {
                bus.AddDiagnosticEventListener(runs);
                bus.ConfigureMessageBus(
                    h => h.UseConsume(
                        new ConsumerMiddlewareConfiguration(
                            (_, next) => async context =>
                            {
                                var delivery = context.CancellationToken;
                                context.CancellationToken = cancellation.Token;

                                try
                                {
                                    await next(context);
                                }
                                finally
                                {
                                    context.CancellationToken = delivery;
                                }
                            },
                            "CancelTheDelivery"),
                        before: "Retry"));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new Confirm(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            [
                AttemptStarted,
                SagaConflict,
                AttemptStarted,
                SagaConflict,
                AttemptStarted,
                AttemptFailed
            ],
            runs.All.Select(r => r.Kind));
        Assert.Single(harness.DeadLettered<Confirm>());
    }

    [Fact]
    public async Task Consumer_Should_FailAtOnce_When_AHandlerThatIsNoSagaConflicts()
    {
        // arrange
        var runs = new Runs();
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            configure: bus => bus.AddDiagnosticEventListener(runs));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new Recount());
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal([AttemptStarted, AttemptFailed], runs.All.Select(r => r.Kind));
        Assert.Single(harness.DeadLettered<Recount>());
    }

    [Fact]
    public async Task Saga_Should_NotRepeatTheStep_When_ADispatchAfterItsCommitConflicts()
    {
        // arrange
        var runs = new Runs();
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            configure: bus =>
            {
                bus.AddDiagnosticEventListener(runs);
                bus.ConfigureMessageBus(
                    h => h.UseDispatch(
                        new DispatchMiddlewareConfiguration(
                            (_, next) => context => context.Message is ParallelDone
                                ? throw new DbUpdateConcurrencyException()
                                : next(context),
                            "FailTheFinalEvent")));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        // The one conflict is that of the overlapping replies.
        Assert.Single(runs.All, r => r.Kind == SagaConflict);
        var failed = Assert.Single(runs.All, r => r.Kind == AttemptFailed);
        Assert.IsType<DbUpdateConcurrencyException>(failed.Exception);
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false, false)]
    [InlineData(StoreKind.Postgres, false, true)]
    [InlineData(StoreKind.Postgres, true, false)]
    [InlineData(StoreKind.Postgres, true, true)]
    [InlineData(StoreKind.DbContext, false, false)]
    [InlineData(StoreKind.DbContext, false, true)]
    [InlineData(StoreKind.DbContext, true, false)]
    [InlineData(StoreKind.DbContext, true, true)]
    public async Task Saga_Should_FailTheSecondStart_When_TheRunningStateHasNoTransitionForIt(
        StoreKind store,
        bool useTransaction,
        bool atOnce)
    {
        // arrange
        await using var provider = await StartSingleAsync(
            store,
            useTransaction,
            atOnce,
            restartable: false);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartSingle(s_sagaId));
        if (!atOnce)
        {
            await harness.WaitUntilIdleAsync(TestToken);
            await harness.AdvanceAsync(TimeSpan.FromMinutes(30), TestToken);
        }

        await PublishAsync(provider, new StartSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        // The timeout of the first instance is due an hour after its start.
        await harness.AdvanceAsync(TimeSpan.FromMinutes(atOnce ? 60 : 30), TestToken);
        var expired = harness.Published<Expired>().Count;
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        var dead = Assert.Single(harness.DeadLettered<StartSingle>());
        Assert.Equal(
            "No transition defined for event 'StartSingle' in state 'Waiting'.",
            dead.Exception?.Message);
        Assert.Equal(
            [(StateNames.Initial, "Waiting"), ("Waiting", StateNames.TimedOut)],
            harness.Transitioned<ParallelState>().Select(t => (t.From, t.To)));
        Assert.Equal((1, 1), (expired, harness.Consumed<SagaTimedOutEvent>().Count));
        Assert.Equal(0, await CountSagaStatesAsync(provider));
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false, false)]
    [InlineData(StoreKind.Postgres, false, true)]
    [InlineData(StoreKind.Postgres, true, false)]
    [InlineData(StoreKind.Postgres, true, true)]
    [InlineData(StoreKind.DbContext, false, false)]
    [InlineData(StoreKind.DbContext, false, true)]
    [InlineData(StoreKind.DbContext, true, false)]
    [InlineData(StoreKind.DbContext, true, true)]
    public async Task Saga_Should_HandleBothStarts_When_TheRunningStateHasATransitionForTheStart(
        StoreKind store,
        bool useTransaction,
        bool atOnce)
    {
        // arrange
        await using var provider = await StartSingleAsync(
            store,
            useTransaction,
            atOnce,
            restartable: true);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartSingle(s_sagaId));
        if (!atOnce)
        {
            await harness.WaitUntilIdleAsync(TestToken);
        }

        await PublishAsync(provider, new StartSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            [(StateNames.Initial, "Waiting"), ("Waiting", "Restarted")],
            harness.Transitioned<ParallelState>().Select(t => (t.From, t.To)));
        Assert.Empty(harness.Failed());
        Assert.Equal(1, await CountSagaStatesAsync(provider));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_KeepTheRunningInstance_When_ANewOneWouldEndAtOnce(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        await using var provider = await StartSingleAsync(
            store,
            useTransaction,
            atOnce: false,
            restartable: false);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new StartSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // act
        await PublishAsync(provider, new CloseSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var dead = Assert.Single(harness.DeadLettered<CloseSingle>());
        Assert.Equal(
            "No transition defined for event 'CloseSingle' in state 'Waiting'.",
            dead.Exception?.Message);
        Assert.Empty(harness.Published<Closed>());
        Assert.Equal(1, await CountSagaStatesAsync(provider));
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_LeaveNoState_When_ANewInstanceEndsAtOnce(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        await using var provider = await StartSingleAsync(
            store,
            useTransaction,
            atOnce: false,
            restartable: false);
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new CloseSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), TestToken);

        // assert
        Assert.Single(harness.Published<Closed>());
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
        harness.Verify();
    }

    [Theory]
    [InlineData(InboxSetup.AfterTransaction, typeof(SagaExecutionException))]
    [InlineData(InboxSetup.Alone, typeof(DbUpdateConcurrencyException))]
    [InlineData(InboxSetup.BeforeTransaction, typeof(DbUpdateConcurrencyException))]
    public async Task Saga_Should_RepeatTheSameAttempt_When_ItsCreationConflictsWithAnInbox(
        InboxSetup setup,
        Type expectedError)
    {
        // arrange
        var runs = new Runs();
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            persistence: ef =>
            {
                if (setup == InboxSetup.AfterTransaction)
                {
                    ef.UseTransaction();
                }

                ef.UsePostgresInbox();
                if (setup == InboxSetup.BeforeTransaction)
                {
                    ef.UseTransaction();
                }
            },
            configure: bus => bus
                .AddDiagnosticEventListener(runs)
                .AddSaga(() => new SingleSaga(creation: null, restartable: false)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await PublishAsync(provider, new StartSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // act
        await PublishAsync(provider, new StartSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            [(AttemptStarted, 1), (SagaConflict, 1), (AttemptStarted, 1), (AttemptFailed, 1)],
            runs.OfTheConflictedMessage().Select(r => (r.Kind, r.Attempt!.Value)));
        var dead = Assert.Single(harness.DeadLettered<StartSingle>());
        Assert.IsType(expectedError, dead.Exception);
    }

    [Theory]
    [InlineData(1, 2, 0)]
    [InlineData(int.MaxValue, 11, 1)]
    public async Task Saga_Should_CreateAgain_When_TheInstanceIsGoneAtTheRepeat(
        int failures,
        int expectedSaves,
        int expectedDeadLetters)
    {
        // arrange
        var conflicting = new FailingStore(
            save => save <= failures ? new StaleStateException() : null,
            hasState: false);
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            sagaStore: conflicting,
            configure: bus => bus
                .AddSaga(() => new SingleSaga(creation: null, restartable: false)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartSingle(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(expectedSaves, conflicting.Saves);
        Assert.Equal(expectedDeadLetters, harness.DeadLettered<StartSingle>().Count);
    }

    [Theory]
    [InlineData(StoreKind.Postgres, false)]
    [InlineData(StoreKind.Postgres, true)]
    [InlineData(StoreKind.DbContext, false)]
    [InlineData(StoreKind.DbContext, true)]
    public async Task Saga_Should_IgnoreTheReply_When_TheOtherReplyEndedTheSagaUnderItsStep(
        StoreKind store,
        bool useTransaction)
    {
        // arrange
        var runs = new Runs();
        var firstReply = new AttemptEnd(typeof(FirstDone));
        var replies = new Overlap();
        await using var provider = await StartAsync(
            store,
            useTransaction,
            useOutbox: useTransaction,
            configure: bus => bus
                .AddDiagnosticEventListener(runs)
                .AddDiagnosticEventListener(firstReply)
                .AddSaga(() => new ClosingSaga(replies, firstReply)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartClosing(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var conflict = Assert.Single(runs.All, r => r.Kind == SagaConflict);
        Assert.Equal(typeof(SecondDone), conflict.Message);
        Assert.Empty(harness.Failed());
        Assert.Equal(0, await CountSagaStatesAsync(provider));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres)]
    [InlineData(StoreKind.DbContext)]
    public async Task Saga_Should_CompleteAndPublishOnce_When_TheInboxClaimIsRolledBack(
        StoreKind store)
    {
        // arrange
        await using var provider = await StartAsync(
            store,
            useTransaction: false,
            useOutbox: true,
            persistence: ef => ef.UseTransaction().UsePostgresInbox());
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var states = await CountSagaStatesAsync(provider);
        Assert.Equal(
            (1, 0, 0, 0),
            (
                harness.Published<ParallelDone>().Count,
                harness.Failed().Count,
                harness.DeadLettered().Count,
                states
            ));
        harness.Verify();
    }

    [Theory]
    [InlineData(StoreKind.Postgres, InboxSetup.Alone)]
    [InlineData(StoreKind.Postgres, InboxSetup.BeforeTransaction)]
    [InlineData(StoreKind.DbContext, InboxSetup.Alone)]
    [InlineData(StoreKind.DbContext, InboxSetup.BeforeTransaction)]
    public async Task Saga_Should_FailTheAttempt_When_TheInboxClaimIsCommittedOnItsOwn(
        StoreKind store,
        InboxSetup setup)
    {
        // arrange
        var runs = new Runs();
        await using var provider = await StartAsync(
            store,
            useTransaction: false,
            useOutbox: setup == InboxSetup.BeforeTransaction,
            persistence: ef =>
            {
                ef.UsePostgresInbox();
                if (setup == InboxSetup.BeforeTransaction)
                {
                    ef.UseTransaction();
                }
            },
            configure: bus => bus.AddDiagnosticEventListener(runs));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        var report = Assert.Throws<MessageBusTestHarnessException>(harness.Verify);
        Assert.StartsWith("A handler failed and the test never read", report.Message);
        Assert.Equal(
            [AttemptStarted, SagaConflict, AttemptStarted, AttemptFailed],
            runs.OfTheConflictedMessage().Select(r => r.Kind));
        var dead = Assert.Single(harness.DeadLettered());
        Assert.IsType<DbUpdateConcurrencyException>(dead.Exception);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saga_Should_FailTheAttempt_When_TheRepeatFindsItsClaimInAnyInbox(
        bool claimThrows)
    {
        // arrange
        var runs = new Runs();
        var inbox = new KeepingInbox(claimThrows);
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            configure: bus =>
            {
                bus.Services.AddSingleton<IMessageInbox>(inbox);
                bus.UseInboxCore().AddDiagnosticEventListener(runs);
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        Assert.Equal(
            [AttemptStarted, SagaConflict, AttemptStarted, AttemptFailed],
            runs.OfTheConflictedMessage().Select(r => r.Kind));
        var dead = Assert.Single(harness.DeadLettered());
        Assert.IsType<DbUpdateConcurrencyException>(dead.Exception);
    }

    [Fact]
    public async Task Saga_Should_SkipThePolicyRetryByTheInbox_When_TheClaimIsCommittedOnItsOwn()
    {
        // arrange
        var runs = new Runs();
        var recorder = new DeliveryRecorder();
        var inboxLogs = FakeLogging.CreateProvider<ConsumeInboxMiddleware>();
        await using var provider = await StartAsync(
            StoreKind.Postgres,
            useTransaction: false,
            persistence: ef => ef.UsePostgresInbox(),
            configure: bus =>
            {
                bus.Services.AddLogging(logging => logging.AddProvider(inboxLogs));
                bus.AddDiagnosticEventListener(runs)
                    .AddDiagnosticEventListener(recorder)
                    .AddResilience(
                        policy => policy
                            .Default()
                            .Retry(1, TimeSpan.Zero, RetryBackoffType.Constant));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();

        // act
        await PublishAsync(provider, new StartParallel(s_sagaId));
        await harness.WaitUntilIdleAsync(TestToken);

        // assert
        // The conflict of the repeat is not carried into the attempt of the policy.
        Assert.Equal(
            [
                (AttemptStarted, 1),
                (SagaConflict, 1),
                (AttemptStarted, 1),
                (AttemptFailed, 1),
                (AttemptStarted, 2),
                (AttemptSucceeded, 2)
            ],
            runs.OfTheConflictedMessage().Select(r => (r.Kind, r.Attempt!.Value)));
        // The attempt of the policy ends well because the inbox skips the saga.
        var messageId = runs.OfTheConflictedMessage().First().MessageId;
        Assert.Single(recorder.Of(HandlerStarted), f => f.MessageId == messageId);
        Assert.Equal(
            [$"Message {messageId} skipped by inbox for consumer {typeof(ParallelSaga).FullName}."],
            inboxLogs.Collector.GetSnapshot().Select(r => r.Message));
        Assert.Empty(harness.DeadLettered());
    }

    private async Task<ServiceProvider> StartAsync(
        StoreKind store,
        bool useTransaction,
        bool useOutbox = false,
        bool storedScheduler = false,
        ISagaStore? sagaStore = null,
        Overlap? inserts = null,
        Action<IEntityFrameworkCoreBuilder>? persistence = null,
        Action<IMessageBusHostBuilder>? configure = null)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TestDbContext>(
            o =>
            {
                o.UseTestNpgsql(connectionString);
                if (inserts is not null)
                {
                    o.AddInterceptors(new OverlapInserts(inserts));
                }
            });
        if (sagaStore is not null)
        {
            // Registered first, so the store of the provider is not added.
            services.AddSingleton(sagaStore);
        }

        var replies = new Overlap();
        var bus = services
            .AddMessageBusTestHarness()
            .AddMessageBus()
            .AddSaga(() => new ParallelSaga(replies))
            .AddRequestHandler<FirstHandler>()
            .AddRequestHandler<SecondHandler>()
            .AddEventHandler<ParallelDoneHandler>()
            .AddEventHandler<RecountHandler>();
        bus.AddEntityFramework<TestDbContext>(
            ef =>
            {
                if (useOutbox)
                {
                    ef.UsePostgresOutbox();
                }

                if (useTransaction)
                {
                    ef.UseTransaction();
                }

                persistence?.Invoke(ef);

                if (storedScheduler)
                {
                    ef.UsePostgresScheduling();
                }

                if (store == StoreKind.Postgres)
                {
                    ef.AddPostgresSagas();
                }
                else
                {
                    ef.AddSagaCore();
                }
            });
        configure?.Invoke(bus);
        if (storedScheduler)
        {
            // A transport with a scheduling store of its own does not use the one of the
            // DbContext, and this one is added without.
            bus.ConfigureMessageBus(
                b => b.AddTransport(new InMemoryMessagingTransport(static _ => { })));
        }
        else
        {
            bus.AddPostgres(t => t.ConnectionString(connectionString));
        }

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await db.Database.EnsureCreatedAsync(TestToken);
        }

        await provider.GetRequiredService<MessageBusTestHarness>().StartAsync(TestToken);
        return provider;
    }

    // A saga that is started by one message. With atOnce, the two first creating runs are both
    // before their insert when either of them makes it.
    private Task<ServiceProvider> StartSingleAsync(
        StoreKind store,
        bool useTransaction,
        bool atOnce,
        bool restartable)
    {
        var creation = atOnce ? new Overlap() : null;
        return StartAsync(
            store,
            useTransaction,
            inserts: atOnce ? new Overlap() : null,
            configure: bus =>
            {
                bus.Services.AddSingleton<TimeProvider>(new FakeTimeProvider());
                bus.AddSaga(() => new SingleSaga(creation, restartable));
            });
    }

    private static ConsumerMiddlewareConfiguration FailAfter<TMessage>()
        => new(
            (_, next) => async context =>
            {
                await next(context);

                if (context.MessageType?.RuntimeType == typeof(TMessage))
                {
                    throw new InvalidOperationException("The attempt failed.");
                }
            },
            "FailAfterTheStep");

    private static async Task PublishAsync<TMessage>(ServiceProvider provider, TMessage message)
        where TMessage : notnull
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(message, TestToken);
        await transaction.CommitAsync(TestToken);
    }

    private static async Task<int> CountSagaStatesAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        return await db.Set<Mocha.Sagas.EfCore.SagaState>().CountAsync(TestToken);
    }

    private static async Task<int> CountScheduledMessagesAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        return await db.Set<ScheduledMessage>().CountAsync(TestToken);
    }

    // Moves the due time in the database, and wakes the stored scheduler to look again.
    private static async Task MakeScheduledMessagesDueAsync(ServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        await db.Set<ScheduledMessage>()
            .ExecuteUpdateAsync(
                x => x.SetProperty(m => m.ScheduledTime, DateTime.UnixEpoch),
                TestToken);

        var clock = provider.GetRequiredService<TimeProvider>();
        provider.GetRequiredService<ISchedulerSignal>().Notify(clock.GetUtcNow());
    }

    public enum StoreKind
    {
        Postgres,
        DbContext
    }

    public enum InboxSetup
    {
        Alone,
        BeforeTransaction,
        AfterTransaction
    }

    public sealed class ParallelState : SagaStateBase;

    public sealed record StartParallel(Guid SagaId);

    public sealed record First : IEventRequest<FirstDone>;

    public sealed record FirstDone;

    public sealed record Second : IEventRequest<SecondDone>;

    public sealed record SecondDone;

    public sealed record OneDone;

    public sealed record ParallelDone;

    public sealed record ReplySeen;

    public sealed record Confirm(Guid SagaId) : ICorrelatable
    {
        public Guid? CorrelationId => SagaId;
    }

    public sealed record Recount;

    public sealed record StartClosing(Guid SagaId);

    public sealed record StartRacing(Guid SagaId);

    public sealed record RaceEnded;

    public sealed record StartOvertaken(Guid SagaId);

    public sealed record EndedAlone;

    public sealed record EndedAfterBoth;

    public sealed record StartDeadline(Guid SagaId);

    public sealed record StartRefusing(Guid SagaId);

    public sealed record Expired;

    public sealed record Approve;

    public sealed record StartSingle(Guid SagaId);

    public sealed record CloseSingle(Guid SagaId);

    public sealed record Closed;

    public sealed record StartWaiting(Guid SagaId);

    public sealed record Finish(Guid SagaId) : ICorrelatable
    {
        public Guid? CorrelationId => SagaId;
    }

    public sealed class FirstHandler : IEventRequestHandler<First, FirstDone>
    {
        public ValueTask<FirstDone> HandleAsync(First request, CancellationToken cancellationToken)
            => new(new FirstDone());
    }

    public sealed class SecondHandler : IEventRequestHandler<Second, SecondDone>
    {
        public ValueTask<SecondDone> HandleAsync(
            Second request,
            CancellationToken cancellationToken)
            => new(new SecondDone());
    }

    public sealed class ParallelDoneHandler : IEventHandler<ParallelDone>
    {
        public ValueTask HandleAsync(ParallelDone message, CancellationToken cancellationToken)
            => default;
    }

    public sealed class RecountHandler : IEventHandler<Recount>
    {
        public ValueTask HandleAsync(Recount message, CancellationToken cancellationToken)
            => throw new DbUpdateConcurrencyException();
    }

    private sealed class ParallelSaga(Overlap replies) : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<StartParallel>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<FirstDone>()
                .Then((_, _) => replies.Wait())
                .Publish((_, _) => new OneDone())
                .TransitionTo("AwaitingSecond");

            descriptor
                .During("AwaitingBoth")
                .OnReply<SecondDone>()
                .Then((_, _) => replies.Wait())
                .Publish((_, _) => new OneDone())
                .TransitionTo("AwaitingFirst");

            descriptor.During("AwaitingBoth").OnEvent<Confirm>().TransitionTo("AwaitingFirst");

            descriptor
                .During("AwaitingSecond")
                .OnReply<SecondDone>()
                .Publish((_, _) => new ParallelDone())
                .TransitionTo("Done");

            descriptor
                .During("AwaitingFirst")
                .OnReply<FirstDone>()
                .Publish((_, _) => new ParallelDone())
                .TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // The first reply ends the saga while the step of the second one is between load and save.
    private sealed class ClosingSaga(Overlap replies, AttemptEnd firstReply)
        : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<StartClosing>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<FirstDone>()
                .Then((_, _) => replies.Wait())
                .TransitionTo("Done");

            descriptor
                .During("AwaitingBoth")
                .OnReply<SecondDone>()
                .Then(
                    (_, _) =>
                    {
                        replies.Wait();
                        firstReply.Wait();
                    })
                .TransitionTo("AwaitingFirst");

            descriptor.During("AwaitingFirst").OnReply<FirstDone>().TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // Either reply ends the saga, and the step of the second one is between load and delete while
    // the first one ends it.
    private sealed class RacingSaga(Overlap replies, AttemptEnd firstReply) : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<StartRacing>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingEither");

            descriptor
                .During("AwaitingEither")
                .OnReply<FirstDone>()
                .Then((_, _) => replies.Wait())
                .Publish((_, _) => new RaceEnded())
                .TransitionTo("Done");

            descriptor
                .During("AwaitingEither")
                .OnReply<SecondDone>()
                .Then(
                    (_, _) =>
                    {
                        replies.Wait();
                        firstReply.Wait();
                    })
                .Publish((_, _) => new RaceEnded())
                .TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // The second reply changes the state while the step of the first one, which ends the saga, is
    // between load and delete.
    private sealed class OvertakenSaga(Overlap replies, AttemptEnd secondReply)
        : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<StartOvertaken>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<FirstDone>()
                .Then(
                    (_, _) =>
                    {
                        replies.Wait();
                        secondReply.Wait();
                    })
                .Publish((_, _) => new EndedAlone())
                .TransitionTo("Done");

            descriptor
                .During("AwaitingBoth")
                .OnReply<SecondDone>()
                .Then((_, _) => replies.Wait())
                .TransitionTo("AwaitingFirst");

            descriptor
                .During("AwaitingFirst")
                .OnReply<FirstDone>()
                .Publish((_, _) => new EndedAfterBoth())
                .TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // A saga with a timeout. The second reply changes the state while the step of the first one,
    // which would end the saga, is between load and delete.
    private sealed class DeadlineSaga(Overlap replies, AttemptEnd secondReply)
        : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor
                .DuringAny()
                .OnTimeout()
                .Publish((_, _) => new Expired())
                .TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartDeadline>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<FirstDone>()
                .Then(
                    (_, _) =>
                    {
                        replies.Wait();
                        secondReply.Wait();
                    })
                .TransitionTo("Done");

            descriptor
                .During("AwaitingBoth")
                .OnReply<SecondDone>()
                .Then((_, _) => replies.Wait())
                .TransitionTo("AwaitingFirst");

            descriptor
                .During("AwaitingFirst")
                .OnReply<FirstDone>()
                .TransitionTo("AwaitingApproval");

            descriptor.During("AwaitingApproval").OnEvent<Approve>().TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // One instance per ID with a timeout. CloseSingle ends a new instance in the step that
    // creates it.
    private sealed class SingleSaga(Overlap? creation, bool restartable) : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor
                .DuringAny()
                .OnTimeout()
                .Publish((_, _) => new Expired())
                .TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartSingle>()
                .StateFactory(
                    e =>
                    {
                        creation?.Wait();
                        return new ParallelState { Id = e.SagaId };
                    })
                .TransitionTo("Waiting");

            descriptor
                .Initially()
                .OnEvent<CloseSingle>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Publish((_, _) => new Closed())
                .TransitionTo("Done");

            descriptor.During("Waiting").OnEvent<Approve>().TransitionTo("Done");

            if (restartable)
            {
                descriptor.During("Waiting").OnEvent<StartSingle>().TransitionTo("Restarted");
                descriptor.During("Restarted").OnEvent<Approve>().TransitionTo("Done");
            }

            descriptor.Finally("Done");
        }
    }

    // A saga with a timeout that waits from its start on and sends nothing.
    private sealed class WaitingSaga : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor
                .DuringAny()
                .OnTimeout()
                .Publish((_, _) => new Expired())
                .TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartWaiting>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .TransitionTo("Waiting");

            descriptor.During("Waiting").OnEvent<Finish>().TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // A saga with a timeout whose creating step fails after the timeout was scheduled.
    private sealed class RefusingSaga : Saga<ParallelState>
    {
        protected override void Configure(ISagaDescriptor<ParallelState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor.DuringAny().OnTimeout().TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartRefusing>()
                .StateFactory(e => new ParallelState { Id = e.SagaId })
                .Then((_, _) => throw new InvalidOperationException("The start is refused."))
                .TransitionTo("Waiting");

            descriptor.During("Waiting").OnEvent<Approve>().TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // Opens when an attempt of a message of the type has committed, and also when it has failed,
    // so that the test fails instead of waiting for it.
    private sealed class AttemptEnd(Type message)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _ended = new();

        public void Wait() => _ended.Wait(TestContext.Current.CancellationToken);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is AttemptSucceeded or AttemptFailed
                && delivery.Context is IConsumeContext context
                && context.MessageType?.RuntimeType == message)
            {
                _ended.Set();
            }
        }
    }

    private sealed class Overlap
    {
        private readonly Barrier _barrier = new(2);
        private int _arrived;

        // Holds the first two steps until each is at the point where the other one is.
        public void Wait()
        {
            if (Interlocked.Increment(ref _arrived) <= 2)
            {
                _barrier.SignalAndWait(TestContext.Current.CancellationToken);
            }
        }
    }

    // Holds the first two inserts of a saga state through the DbContext until both are due.
    private sealed class OverlapInserts(Overlap inserts) : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            var isInsert = eventData
                .Context!.ChangeTracker.Entries<Mocha.Sagas.EfCore.SagaState>()
                .Any(e => e.State == EntityState.Added);
            if (isInsert)
            {
                inserts.Wait();
            }

            return new(result);
        }
    }

    // Records every run of a consumer attempt and how it ends.
    private sealed class Runs : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public ConcurrentQueue<Run> All { get; } = new();

        public IEnumerable<Run> OfTheConflictedMessage()
        {
            var conflict = Assert.Single(All, r => r.Kind == SagaConflict);
            return All.Where(r => r.MessageId == conflict.MessageId);
        }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is AttemptStarted
                    or SagaConflict
                    or AttemptSucceeded
                    or AttemptFailed
                && delivery.Context is IConsumeContext context)
            {
                All.Enqueue(
                    new Run(
                        context.MessageId!,
                        context.MessageType?.RuntimeType,
                        delivery.Kind,
                        delivery.Attempt,
                        context.Features.Get<RetryFeature>()!.ImmediateRetryCount,
                        delivery.Exception));
            }
        }
    }

    private sealed record Run(
        string MessageId,
        Type? Message,
        MessageDeliveryKind Kind,
        int? Attempt,
        int ImmediateRetries,
        Exception? Exception);

    private sealed class Rollbacks : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private int _count;

        public int Count => Volatile.Read(ref _count);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind == OutboxRolledBack)
            {
                Interlocked.Increment(ref _count);
            }
        }
    }

    // An inbox without a database: it keeps every claim, whatever the attempt does.
    private sealed class KeepingInbox(bool claimThrows) : IMessageInbox
    {
        private readonly ConcurrentDictionary<(string, string), bool> _claims = new();

        public ValueTask<bool> ExistsAsync(
            string messageId,
            string consumerType,
            CancellationToken cancellationToken)
            => new(_claims.ContainsKey((messageId, consumerType)));

        public ValueTask<bool> TryClaimAsync(
            MessageEnvelope envelope,
            string consumerType,
            CancellationToken cancellationToken)
        {
            var isClaimed = _claims.TryAdd((envelope.MessageId!, consumerType), true);

            // The claim is made, but its caller never learns the outcome.
            return isClaimed && claimThrows
                ? throw new TimeoutException()
                : new(isClaimed);
        }

        public ValueTask RecordAsync(
            MessageEnvelope envelope,
            string consumerType,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask<int> CleanupAsync(TimeSpan maxAge, CancellationToken cancellationToken)
            => new(0);
    }

    private sealed class StaleStateException : Exception;

    // A store of the application whose saves fail as long as the failure says so.
    private sealed class FailingStore(Func<int, Exception?> failure, bool hasState = true)
        : ISagaStore
    {
        private int _saves;

        public int Saves => Volatile.Read(ref _saves);

        public Task<ISagaTransaction> StartTransactionAsync(CancellationToken cancellationToken)
            => Task.FromResult<ISagaTransaction>(new Transaction());

        public Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken)
            where T : SagaStateBase
            => failure(Interlocked.Increment(ref _saves)) is { } error
                ? throw error
                : Task.CompletedTask;

        public Task DeleteAsync(Saga saga, Guid id, CancellationToken cancellationToken)
            => Task.CompletedTask;

        public Task<T?> LoadAsync<T>(Saga saga, Guid id, CancellationToken cancellationToken)
            => Task.FromResult(
                hasState
                    ? (T?)(object)new ParallelState { Id = id, State = "AwaitingBoth" }
                    : default);

        public bool IsConflict(Exception exception) => exception is StaleStateException;

        private sealed class Transaction : ISagaTransaction
        {
            public Task CommitAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public Task RollbackAsync(CancellationToken cancellationToken) => Task.CompletedTask;

            public ValueTask DisposeAsync() => default;
        }
    }
}
