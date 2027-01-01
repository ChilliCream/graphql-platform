using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Mocha.Middlewares;
using Mocha.Sagas;
using Mocha.Scheduling;
using Mocha.Testing;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class InMemorySagaConcurrencyTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_Should_Throw_When_StateWasChangedSinceItWasLoaded(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        var loaded = await LoadAsync(store, saga, id);
        await ChangeAsync(storage, saga, id, count: 7);
        loaded!.Count = 1;

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            await store.SaveAsync(saga, loaded, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Equal(ConflictMessage(saga, id), error.Message);
        Assert.Equal(7, storage.Load<CounterState>(saga.Name, id)!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_Should_Throw_When_StateWasDeletedSinceItWasLoaded(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        var loaded = await LoadAsync(store, saga, id);
        storage.Delete(saga.Name, id);

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            await store.SaveAsync(saga, loaded!, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Equal(ConflictMessage(saga, id), error.Message);
        Assert.Equal(0, storage.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_Should_Throw_When_StateOfNewSagaAlreadyExists(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            var created = new CounterState { Id = id, Count = 1 };
            await store.SaveAsync(saga, created, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Equal(ConflictMessage(saga, id), error.Message);
        Assert.Equal(0, storage.Load<CounterState>(saga.Name, id)!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_Should_Throw_When_StateWasInsertedAfterTheLoadFoundNone(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Guid.NewGuid();
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        var missing = await LoadAsync(store, saga, id);
        var other = new InMemorySagaStore(storage);
        var winner = new CounterState { Id = id, Count = 7 };
        await other.SaveAsync(saga, winner, CancellationToken.None);

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            var created = new CounterState { Id = id, Count = 1 };
            await store.SaveAsync(saga, created, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Null(missing);
        Assert.Equal(ConflictMessage(saga, id), error.Message);
        Assert.Equal(7, storage.Load<CounterState>(saga.Name, id)!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteAsync_Should_Throw_When_StateWasChangedSinceItWasLoaded(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        await LoadAsync(store, saga, id);
        await ChangeAsync(storage, saga, id, count: 7);

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            await store.DeleteAsync(saga, id, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Equal(ConflictMessage(saga, id), error.Message);
        Assert.Equal(7, storage.Load<CounterState>(saga.Name, id)!.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteAsync_Should_Throw_When_StateWasDeletedSinceItWasLoaded(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        await LoadAsync(store, saga, id);
        storage.Delete(saga.Name, id);

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            await store.DeleteAsync(saga, id, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Equal(ConflictMessage(saga, id), error.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeleteAsync_Should_RemoveState_When_StateWasNotLoaded(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        await ChangeAsync(storage, saga, id, count: 7);

        // act
        await store.DeleteAsync(saga, id, CancellationToken.None);
        await CommitAsync(transaction);

        // assert
        Assert.Equal(0, storage.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_Should_Write_When_SameScopeChangesTheStateAgain(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var store = new InMemorySagaStore(storage);
        var state = new CounterState { Count = 1 };
        var transaction = await BeginAsync(store, inTransaction);

        // act
        await store.SaveAsync(saga, state, CancellationToken.None);
        state.Count = 2;
        await store.SaveAsync(saga, state, CancellationToken.None);
        var saved = await LoadAsync(store, saga, state.Id);
        await store.DeleteAsync(saga, state.Id, CancellationToken.None);
        await CommitAsync(transaction);

        // assert
        Assert.Equal(2, saved!.Count);
        Assert.Equal(0, storage.Count);
    }

    [Fact]
    public async Task SaveAsync_Should_Write_When_StateIsReloadedAfterAConflict()
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var stale = await LoadAsync(store, saga, id);
        await ChangeAsync(storage, saga, id, count: 7);
        await Assert.ThrowsAsync<SagaConcurrencyException>(
            () => store.SaveAsync(saga, stale!, CancellationToken.None));

        // act
        var reloaded = await LoadAsync(store, saga, id);
        reloaded!.Count++;
        await store.SaveAsync(saga, reloaded, CancellationToken.None);

        // assert
        Assert.Equal(8, storage.Load<CounterState>(saga.Name, id)!.Count);
    }

    [Fact]
    public async Task DeleteAsync_Should_RemoveState_When_ATransactionOfTheScopeChangedIt()
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        await LoadAsync(store, saga, id);
        var transaction = await BeginAsync(store, inTransaction: true);
        var loaded = await LoadAsync(store, saga, id);
        await store.SaveAsync(saga, loaded!, CancellationToken.None);
        await CommitAsync(transaction);

        // act
        await store.DeleteAsync(saga, id, CancellationToken.None);

        // assert
        Assert.Equal(0, storage.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveAsync_Should_Throw_When_ALaterLoadFoundNoState(bool inTransaction)
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var id = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await BeginAsync(store, inTransaction);
        await LoadAsync(store, saga, id);
        storage.Delete(saga.Name, id);
        var missing = await LoadAsync(store, saga, id);

        // act
        var error = await Assert.ThrowsAsync<SagaConcurrencyException>(async () =>
        {
            var created = new CounterState { Id = id, Count = 1 };
            await store.SaveAsync(saga, created, CancellationToken.None);
            await CommitAsync(transaction);
        });

        // assert
        Assert.Null(missing);
        Assert.Equal(ConflictMessage(saga, id), error.Message);
        Assert.Equal(0, storage.Count);
    }

    [Fact]
    public async Task CommitAsync_Should_WriteNothing_When_OneStateOfTheTransactionConflicts()
    {
        // arrange
        var saga = new CounterSaga();
        var storage = new InMemorySagaStateStorage();
        var unchanged = Seed(storage, saga);
        var changed = Seed(storage, saga);
        var store = new InMemorySagaStore(storage);
        var transaction = await store.StartTransactionAsync(CancellationToken.None);
        var first = await LoadAsync(store, saga, unchanged);
        var second = await LoadAsync(store, saga, changed);
        first!.Count = 1;
        await store.SaveAsync(saga, first, CancellationToken.None);
        await store.SaveAsync(saga, new CounterState(), CancellationToken.None);
        await store.SaveAsync(saga, second!, CancellationToken.None);
        await ChangeAsync(storage, saga, changed, count: 7);

        // act
        await Assert.ThrowsAsync<SagaConcurrencyException>(
            () => transaction.CommitAsync(CancellationToken.None));

        // assert
        Assert.Equal(0, storage.Load<CounterState>(saga.Name, unchanged)!.Count);
        Assert.Equal(7, storage.Load<CounterState>(saga.Name, changed)!.Count);
        Assert.Equal(2, storage.Count);
    }

    [Fact]
    public async Task Saga_Should_CompleteAndPublishOnce_When_OverlappingRepliesAreRetried()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await CreateBusAsync(
            probe,
            b => b.AddResilience(p => p.Default().Retry(3, TimeSpan.FromMilliseconds(1))));
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StartParallel(), ct);
        await probe.Done.Task.WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal(2, probe.Arrived);
        Assert.Equal(1, probe.Published);
        Assert.Equal(0, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
        Assert.IsType<SagaConcurrencyException>(Assert.Single(probe.Errors));
    }

    [Fact]
    public async Task Saga_Should_CompleteAndPublishOnce_When_OverlappingRepliesHaveNoPolicy()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, _ => { });
        using var scope = provider.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StartParallel(), ct);
        await probe.Done.Task.WaitAsync(s_timeout, ct);

        // assert
        Assert.Equal(2, probe.Arrived);
        Assert.Equal(1, probe.Published);
        Assert.Equal(0, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
        Assert.IsType<SagaConcurrencyException>(Assert.Single(probe.Errors));
    }

    [Fact]
    public async Task Saga_Should_PublishTheFinalEventOnce_When_TwoOverlappingStepsEndIt()
    {
        // arrange
        var probe = new Probe();
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        var builder = services
            .AddMessageBusTestHarness()
            .AddMessageBus()
            .AddSaga(() => new RacingSaga(probe))
            .AddRequestHandler<FirstHandler>()
            .AddRequestHandler<SecondHandler>();
        builder.AddInMemory();
        await using var provider = services.BuildServiceProvider();
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await harness.StartAsync(TestContext.Current.CancellationToken);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StartParallel(), TestContext.Current.CancellationToken);
        await harness.WaitUntilIdleAsync(TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(
            (1, 0, 0, 0),
            (
                harness.Published<ParallelDone>().Count,
                harness.Failed().Count,
                harness.DeadLettered().Count,
                provider.GetRequiredService<InMemorySagaStateStorage>().Count
            ));
        harness.Verify();
    }

    [Fact]
    public async Task Saga_Should_KeepItsTimeout_When_TheRepeatOfAnEndingStepDoesNotEndIt()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var probe = new Probe();
        var secondReply = new SecondReplyEnd();
        await using var provider = await CreateHarnessAsync(
            bus => bus
                .AddDiagnosticEventListener(secondReply)
                .AddSaga(() => new DeadlineSaga(probe, secondReply)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StartParallel(), ct);
        await harness.WaitUntilIdleAsync(ct);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        Assert.Equal(
            (1, 0, 0),
            (
                harness.Published<Expired>().Count,
                harness.Failed().Count,
                provider.GetRequiredService<InMemorySagaStateStorage>().Count
            ));
        harness.Verify();
    }

    [Fact]
    public async Task Saga_Should_CancelItsTimeout_When_TheCreatingStepFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await CreateHarnessAsync(
            bus => bus.AddSaga(() => new RefusingSaga()));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new StartParallel(), ct);
        await harness.WaitUntilIdleAsync(ct);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        Assert.Single(harness.Failed<StartParallel>());
        Assert.Single(harness.Scheduled<SagaTimedOutEvent>());
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
    }

    [Fact]
    public async Task Saga_Should_CancelItsTimeout_When_ALaterDispatchOfTheEndingStepFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await CreateHarnessAsync(
            bus =>
            {
                bus.AddSaga(() => new WaitingSaga());
                bus.ConfigureMessageBus(
                    h => h.UseDispatch(
                        new DispatchMiddlewareConfiguration(
                            (_, next) => context => context.Message is ParallelDone
                                ? throw new InvalidOperationException()
                                : next(context),
                            "FailTheFinalEvent")));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new StartParallel(), ct);
        await harness.WaitUntilIdleAsync(ct);
        var sagaId = harness.Published<Started>()[0].Message.SagaId;

        // act
        await bus.PublishAsync(new Stop(sagaId), ct);
        await harness.WaitUntilIdleAsync(ct);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        Assert.Single(harness.Failed<Stop>());
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
    }

    [Fact]
    public async Task Saga_Should_KeepItsTimeout_When_AMiddlewareSwallowsTheFailedEndingStep()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var storage = new InMemorySagaStateStorage();
        await using var provider = await CreateHarnessAsync(
            bus =>
            {
                bus.Services.AddSingleton(storage);
                // Another writer saves its own copy of the state while the ending step runs,
                // so that the commit of that step fails.
                bus.AddSaga(
                    () => new WaitingSaga(
                        (saga, state) => storage.Save(
                            saga.Name,
                            state.Id,
                            new CounterState { Id = state.Id, State = state.State })));
                bus.ConfigureMessageBus(
                    h => h.UseConsume(
                        new ConsumerMiddlewareConfiguration(
                            (_, next) => async context =>
                            {
                                try
                                {
                                    await next(context);
                                }
                                catch (SagaConcurrencyException)
                                {
                                    // The delivery succeeds although the step did not.
                                }
                            },
                            "SwallowTheConflict")));
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new StartParallel(), ct);
        await harness.WaitUntilIdleAsync(ct);
        var sagaId = harness.Published<Started>()[0].Message.SagaId;

        // act
        await bus.PublishAsync(new Stop(sagaId), ct);
        await harness.WaitUntilIdleAsync(ct);
        var kept = storage.Count;
        await harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        Assert.Equal(1, kept);
        Assert.Single(harness.Consumed<SagaTimedOutEvent>());
        Assert.Equal(0, storage.Count);
    }

    [Fact]
    public async Task Saga_Should_Complete_When_TheCancelOfItsTimeoutFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var store = new FailingCancelStore();
        await using var provider = await CreateHarnessAsync(
            bus =>
            {
                // Registered before the transport, so that it is asked to cancel first.
                bus.Services.AddSingleton(
                    new ScheduledMessageStoreRegistration(
                        transportType: null,
                        "in-memory-transport:",
                        typeof(FailingCancelStore),
                        isFallback: true));
                bus.Services.AddSingleton(store);
                bus.AddSaga(() => new WaitingSaga());
            });
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(new StartParallel(), ct);
        await harness.WaitUntilIdleAsync(ct);
        var sagaId = harness.Published<Started>()[0].Message.SagaId;

        // act
        await bus.PublishAsync(new Stop(sagaId), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(1, store.Cancels);
        Assert.Single(harness.Published<ParallelDone>());
        Assert.Empty(harness.Failed());
        Assert.Equal(0, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saga_Should_FailTheSecondStart_When_TheRunningStateHasNoTransitionForIt(
        bool atOnce)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var creation = atOnce ? new Probe() : null;
        await using var provider = await CreateHarnessAsync(
            bus => bus.AddSaga(() => new SingleSaga(creation, restartable: false)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var id = Guid.NewGuid();

        // act
        await bus.PublishAsync(new StartSingle(id), ct);
        if (!atOnce)
        {
            await harness.WaitUntilIdleAsync(ct);
            await harness.AdvanceAsync(TimeSpan.FromMinutes(30), ct);
        }

        await bus.PublishAsync(new StartSingle(id), ct);
        await harness.WaitUntilIdleAsync(ct);
        // The timeout of the first instance is due an hour after its start.
        await harness.AdvanceAsync(TimeSpan.FromMinutes(atOnce ? 60 : 30), ct);
        var expired = harness.Published<Expired>().Count;
        await harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        var failed = Assert.Single(harness.Failed<StartSingle>());
        Assert.Equal(
            "No transition defined for event 'StartSingle' in state 'Waiting'.",
            failed.Exception.Message);
        Assert.Equal(
            [(StateNames.Initial, "Waiting"), ("Waiting", StateNames.TimedOut)],
            harness.Transitioned<CounterState>().Select(t => (t.From, t.To)));
        Assert.Equal((1, 1), (expired, harness.Consumed<SagaTimedOutEvent>().Count));
        Assert.Equal(0, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Saga_Should_HandleBothStarts_When_TheRunningStateHasATransitionForTheStart(
        bool atOnce)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var creation = atOnce ? new Probe() : null;
        await using var provider = await CreateHarnessAsync(
            bus => bus.AddSaga(() => new SingleSaga(creation, restartable: true)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var id = Guid.NewGuid();

        // act
        await bus.PublishAsync(new StartSingle(id), ct);
        if (!atOnce)
        {
            await harness.WaitUntilIdleAsync(ct);
        }

        await bus.PublishAsync(new StartSingle(id), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        Assert.Equal(
            [(StateNames.Initial, "Waiting"), ("Waiting", "Restarted")],
            harness.Transitioned<CounterState>().Select(t => (t.From, t.To)));
        Assert.Empty(harness.Failed());
        Assert.Equal(1, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
        harness.Verify();
    }

    [Fact]
    public async Task Saga_Should_KeepTheRunningInstance_When_ANewOneWouldEndAtOnce()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await CreateHarnessAsync(
            bus => bus.AddSaga(() => new SingleSaga(creation: null, restartable: false)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var id = Guid.NewGuid();
        await bus.PublishAsync(new StartSingle(id), ct);
        await harness.WaitUntilIdleAsync(ct);

        // act
        await bus.PublishAsync(new CloseSingle(id), ct);
        await harness.WaitUntilIdleAsync(ct);

        // assert
        var failed = Assert.Single(harness.Failed<CloseSingle>());
        Assert.Equal(
            "No transition defined for event 'CloseSingle' in state 'Waiting'.",
            failed.Exception.Message);
        Assert.Empty(harness.Published<Closed>());
        Assert.Equal(1, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
    }

    [Fact]
    public async Task Saga_Should_LeaveNoState_When_ANewInstanceEndsAtOnce()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        await using var provider = await CreateHarnessAsync(
            bus => bus.AddSaga(() => new SingleSaga(creation: null, restartable: false)));
        var harness = provider.GetRequiredService<MessageBusTestHarness>();
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new CloseSingle(Guid.NewGuid()), ct);
        await harness.WaitUntilIdleAsync(ct);
        await harness.AdvanceAsync(TimeSpan.FromHours(1), ct);

        // assert
        Assert.Single(harness.Published<Closed>());
        Assert.Empty(harness.Consumed<SagaTimedOutEvent>());
        Assert.Equal(0, provider.GetRequiredService<InMemorySagaStateStorage>().Count);
        harness.Verify();
    }

    private static async Task<ServiceProvider> CreateHarnessAsync(
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton<TimeProvider>(new FakeTimeProvider());
        services.AddInMemorySagas();
        var builder = services
            .AddMessageBusTestHarness()
            .AddMessageBus()
            .AddRequestHandler<FirstHandler>()
            .AddRequestHandler<SecondHandler>();
        configure(builder);
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();
        await provider
            .GetRequiredService<MessageBusTestHarness>()
            .StartAsync(TestContext.Current.CancellationToken);
        return provider;
    }

    private static Guid Seed(InMemorySagaStateStorage storage, CounterSaga saga)
    {
        var state = new CounterState();
        storage.Save(saga.Name, state.Id, state);
        return state.Id;
    }

    private static Task<CounterState?> LoadAsync(InMemorySagaStore store, CounterSaga saga, Guid id)
        => store.LoadAsync<CounterState>(saga, id, CancellationToken.None);

    // Changes the state the way another consumer does, in a store of its own.
    private static async Task ChangeAsync(
        InMemorySagaStateStorage storage,
        CounterSaga saga,
        Guid id,
        int count)
    {
        var other = new InMemorySagaStore(storage);
        var state = await LoadAsync(other, saga, id);
        state!.Count = count;
        await other.SaveAsync(saga, state, CancellationToken.None);
    }

    private static async Task<ISagaTransaction?> BeginAsync(
        InMemorySagaStore store,
        bool inTransaction)
        => inTransaction ? await store.StartTransactionAsync(CancellationToken.None) : null;

    private static Task CommitAsync(ISagaTransaction? transaction)
        => transaction?.CommitAsync(CancellationToken.None) ?? Task.CompletedTask;

    private static string ConflictMessage(CounterSaga saga, Guid id)
        => $"The state '{id}' of the saga '{saga.Name}' was changed, deleted or inserted "
            + "since it was loaded.";

    private static async Task<ServiceProvider> CreateBusAsync(
        Probe probe,
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(probe);
        services.AddInMemorySagas();
        var builder = services
            .AddMessageBus()
            .AddSaga(() => new ParallelSaga(probe))
            .AddRequestHandler<FirstHandler>()
            .AddRequestHandler<SecondHandler>()
            .AddEventHandler<ParallelDoneHandler>();
        builder.ConfigureMessageBus(h => h.UseConsume(probe.CreateMiddleware()));
        configure(builder);
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        return provider;
    }

    public sealed class CounterState : SagaStateBase
    {
        public int Count { get; set; }
    }

    private sealed class CounterSaga : Saga<CounterState>
    {
        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
        {
        }
    }

    public sealed record StartParallel;

    public sealed record First : IEventRequest<FirstDone>;

    public sealed record FirstDone;

    public sealed record Second : IEventRequest<SecondDone>;

    public sealed record SecondDone;

    public sealed record ParallelDone;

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

    public sealed class ParallelDoneHandler(Probe probe) : IEventHandler<ParallelDone>
    {
        public ValueTask HandleAsync(ParallelDone message, CancellationToken cancellationToken)
        {
            probe.RecordPublished();
            return default;
        }
    }

    public sealed class ParallelSaga : Saga<CounterState>
    {
        private readonly Probe _probe;

        public ParallelSaga(Probe probe)
        {
            _probe = probe;
        }

        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<StartParallel>()
                .StateFactory(_ => new CounterState())
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<FirstDone>()
                .Then((_, _) => _probe.Overlap())
                .TransitionTo("AwaitingSecond");

            descriptor
                .During("AwaitingBoth")
                .OnReply<SecondDone>()
                .Then((_, _) => _probe.Overlap())
                .TransitionTo("AwaitingFirst");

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

    // Either reply ends the saga, each on a step that started before the other one ended it.
    private sealed class RacingSaga(Probe probe) : Saga<CounterState>
    {
        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<StartParallel>()
                .StateFactory(_ => new CounterState())
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingEither");

            descriptor
                .During("AwaitingEither")
                .OnReply<FirstDone>()
                .Then((_, _) => probe.OverlapOnce())
                .Publish((_, _) => new ParallelDone())
                .TransitionTo("Done");

            descriptor
                .During("AwaitingEither")
                .OnReply<SecondDone>()
                .Then((_, _) => probe.OverlapOnce())
                .Publish((_, _) => new ParallelDone())
                .TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    public sealed record Expired;

    public sealed record Approve;

    public sealed record StartSingle(Guid SagaId);

    public sealed record CloseSingle(Guid SagaId);

    public sealed record Closed;

    public sealed record Started(Guid SagaId);

    public sealed record Stop(Guid SagaId) : ICorrelatable
    {
        public Guid? CorrelationId => SagaId;
    }

    // A saga with a timeout. The second reply changes the state while the step of the first one,
    // which would end the saga, is between load and delete.
    private sealed class DeadlineSaga(Probe probe, SecondReplyEnd secondReply)
        : Saga<CounterState>
    {
        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor
                .DuringAny()
                .OnTimeout()
                .Publish((_, _) => new Expired())
                .TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartParallel>()
                .StateFactory(_ => new CounterState())
                .Send((_, _) => new First())
                .Send((_, _) => new Second())
                .TransitionTo("AwaitingBoth");

            descriptor
                .During("AwaitingBoth")
                .OnReply<FirstDone>()
                .Then(
                    (_, _) =>
                    {
                        probe.OverlapOnce();
                        secondReply.Wait();
                    })
                .TransitionTo("Done");

            descriptor
                .During("AwaitingBoth")
                .OnReply<SecondDone>()
                .Then((_, _) => probe.OverlapOnce())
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
    private sealed class SingleSaga(Probe? creation, bool restartable) : Saga<CounterState>
    {
        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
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
                        creation?.OverlapOnce();
                        return new CounterState { Id = e.SagaId };
                    })
                .TransitionTo("Waiting");

            descriptor
                .Initially()
                .OnEvent<CloseSingle>()
                .StateFactory(e => new CounterState { Id = e.SagaId })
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

    // A saga with a timeout that waits from its start on until it is stopped.
    private sealed class WaitingSaga(Action<Saga, CounterState>? whileStopping = null)
        : Saga<CounterState>
    {
        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor.DuringAny().OnTimeout().TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartParallel>()
                .StateFactory(_ => new CounterState())
                .Publish((_, state) => new Started(state.Id))
                .TransitionTo("Waiting");

            descriptor
                .During("Waiting")
                .OnEvent<Stop>()
                .Then((state, _) => whileStopping?.Invoke(this, state))
                .Publish((_, _) => new ParallelDone())
                .TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // A saga with a timeout whose creating step fails after the timeout was scheduled.
    private sealed class RefusingSaga : Saga<CounterState>
    {
        protected override void Configure(ISagaDescriptor<CounterState> descriptor)
        {
            descriptor.Timeout(TimeSpan.FromHours(1));
            descriptor.DuringAny().OnTimeout().TransitionTo(StateNames.TimedOut);

            descriptor
                .Initially()
                .OnEvent<StartParallel>()
                .StateFactory(_ => new CounterState())
                .Then((_, _) => throw new InvalidOperationException("The start is refused."))
                .TransitionTo("Waiting");

            descriptor.During("Waiting").OnEvent<Approve>().TransitionTo("Done");

            descriptor.Finally("Done");
        }
    }

    // Opens when an attempt of the second reply has committed, and also when it has failed, so
    // that the test fails instead of waiting for it.
    private sealed class SecondReplyEnd
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly ManualResetEventSlim _ended = new();

        public void Wait() => _ended.Wait(TestContext.Current.CancellationToken);

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind
                    is MessageDeliveryKind.AttemptSucceeded
                        or MessageDeliveryKind.AttemptFailed
                && delivery.Context is IConsumeContext context
                && context.MessageType?.RuntimeType == typeof(SecondDone))
            {
                _ended.Set();
            }
        }
    }

    private sealed class FailingCancelStore : IScheduledMessageStore
    {
        private int _cancels;

        public int Cancels => Volatile.Read(ref _cancels);

        public ValueTask<string> PersistAsync(
            IDispatchContext context,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask<bool> CancelAsync(string token, CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _cancels);
            throw new TimeoutException();
        }
    }

    public sealed class Probe
    {
        private readonly Barrier _barrier = new(2);
        private int _arrived;
        private int _published;

        public int Arrived => Volatile.Read(ref _arrived);

        public int Published => Volatile.Read(ref _published);

        public ConcurrentQueue<Exception> Errors { get; } = new();

        public TaskCompletionSource Done { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        // Holds both replies until each has loaded the state that the other one changes.
        public void Overlap()
        {
            Interlocked.Increment(ref _arrived);
            _barrier.SignalAndWait(TestContext.Current.CancellationToken);
        }

        // A repeated step meets no other one.
        public void OverlapOnce()
        {
            if (Interlocked.Increment(ref _arrived) <= 2)
            {
                _barrier.SignalAndWait(TestContext.Current.CancellationToken);
            }
        }

        public void RecordPublished()
        {
            Interlocked.Increment(ref _published);
            Done.TrySetResult();
        }

        public ConsumerMiddlewareConfiguration CreateMiddleware()
            => new(
                (_, next) => async context =>
                {
                    try
                    {
                        await next(context);
                    }
                    catch (Exception ex)
                    {
                        Errors.Enqueue(ex);
                        throw;
                    }
                },
                "ObserveOverlap");
    }
}
