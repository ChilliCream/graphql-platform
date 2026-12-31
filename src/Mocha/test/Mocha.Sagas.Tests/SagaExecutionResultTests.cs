using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Sagas.Tests;

public class SagaExecutionResultTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly Guid s_orderId = new("0b6f3c52-7a1d-4f43-9a55-3f0f6f1f2a10");

    [Fact]
    public async Task Result_Should_ReportSavedWithoutPreviousState_When_SagaIsCreated()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        var observation = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Null(observation.Error);
        Assert.Equal(
            new SagaExecutionResult("order-saga", s_orderId, null, "Placed", SagaOutcome.Saved),
            observation.Result);
        Assert.Equal("Placed", observation.CapturedState);
    }

    [Fact]
    public async Task Result_Should_ReportPreviousAndNewState_When_SagaTransitions()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // act
        var observation = await PublishAsync(provider, probe, new OrderConfirmed(s_orderId));

        // assert
        Assert.Equal(
            new SagaExecutionResult("order-saga", s_orderId, "Placed", "Confirmed", SagaOutcome.Saved),
            observation.Result);
        Assert.Equal("Confirmed", observation.CapturedState);
    }

    [Fact]
    public async Task Result_Should_ReportRemovedWithFinalState_When_SagaCompletes()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());
        var storage = provider.GetRequiredService<InMemorySagaStateStorage>();
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));
        await PublishAsync(provider, probe, new OrderConfirmed(s_orderId));

        // act
        var observation = await PublishAsync(provider, probe, new OrderShipped(s_orderId));

        // assert
        Assert.Equal(
            new SagaExecutionResult("order-saga", s_orderId, "Confirmed", "Shipped", SagaOutcome.Removed),
            observation.Result);
        Assert.Equal("Shipped", observation.CapturedState);
        Assert.Equal(0, storage.Count);
    }

    [Fact]
    public async Task Result_Should_ReportIgnored_When_MissingInstanceIsIgnored()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<IgnoringOrderSaga>());

        // act
        var observation = await PublishAsync(provider, probe, new OrderConfirmed(s_orderId));

        // assert
        Assert.Null(observation.Error);
        Assert.Equal(
            new SagaExecutionResult("ignoring-order-saga", s_orderId, null, null, SagaOutcome.Ignored),
            observation.Result);
        Assert.Null(observation.CapturedState);
    }

    [Fact]
    public async Task Result_Should_ReportFaultedWithoutState_When_InstanceIsMissing()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        var observation = await PublishAsync(provider, probe, new OrderConfirmed(s_orderId));

        // assert
        Assert.IsType<SagaInstanceNotFoundException>(observation.Error);
        Assert.Equal(
            new SagaExecutionResult("order-saga", s_orderId, null, null, SagaOutcome.Faulted),
            observation.Result);
        Assert.Null(observation.CapturedState);
    }

    [Fact]
    public async Task Result_Should_ReportFaultedWithLoadedState_When_TransitionThrows()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());
        var storage = provider.GetRequiredService<InMemorySagaStateStorage>();
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // act
        var observation = await PublishAsync(provider, probe, new OrderConfirmed(s_orderId, Fail: true));

        // assert
        Assert.IsType<InvalidOperationException>(observation.Error);
        Assert.Equal(
            new SagaExecutionResult("order-saga", s_orderId, "Placed", "Placed", SagaOutcome.Faulted),
            observation.Result);
        Assert.Null(observation.CapturedState);
        Assert.Equal("Placed", storage.Load<OrderState>("order-saga", s_orderId)!.State);
    }

    [Fact]
    public async Task Result_Should_ReportFaulted_When_CommitFails()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(
            probe,
            b =>
            {
                b.Services.AddScoped<ISagaStore, FailingCommitStore>();
                b.AddSaga<OrderSaga>();
            });
        var storage = provider.GetRequiredService<InMemorySagaStateStorage>();

        // act
        var observation = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Equal("The commit failed.", Assert.IsType<InvalidOperationException>(observation.Error).Message);
        Assert.Equal(
            new SagaExecutionResult("order-saga", s_orderId, null, null, SagaOutcome.Faulted),
            observation.Result);
        Assert.Null(observation.CapturedState);
        Assert.Equal(0, storage.Count);
    }

    [Fact]
    public async Task Result_Should_BeNullDuringTransactionAndStaySaved_When_DispatchFailsAfterCommit()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(
            probe,
            b =>
            {
                b.AddSaga<AnnouncingOrderSaga>();
                b.ConfigureMessageBus(h => h.UseDispatch(new DispatchMiddlewareConfiguration(
                    (_, next) => context => context.Message is OrderAnnounced
                        ? throw new InvalidOperationException("The dispatch failed.")
                        : next(context),
                    "FailAnnouncement")));
            });
        var storage = provider.GetRequiredService<InMemorySagaStateStorage>();

        // act
        var observation = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Equal("The dispatch failed.", Assert.IsType<InvalidOperationException>(observation.Error).Message);
        Assert.Equal([null], probe.ResultsDuringTransaction);
        Assert.Equal(
            new SagaExecutionResult("announcing-order-saga", s_orderId, null, "Placed", SagaOutcome.Saved),
            observation.Result);
        Assert.Equal("Placed", observation.CapturedState);
        Assert.Equal("Placed", storage.Load<OrderState>("announcing-order-saga", s_orderId)!.State);
    }

    [Fact]
    public async Task Result_Should_DescribeLatestAttempt_When_SameContextIsConsumedAgain()
    {
        // arrange
        var probe = new Probe { FailOnAnnouncement = 2 };
        await using var provider = await CreateBusAsync(
            probe,
            b =>
            {
                b.AddSaga<AnnouncingOrderSaga>();
                b.ConfigureMessageBus(h => h.UseConsume(new ConsumerMiddlewareConfiguration(
                    (_, next) => async context =>
                    {
                        await next(context);
                        await next(context);
                    },
                    "ConsumeTwice")));
            });

        // act
        var observation = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Equal("The announcement failed.", Assert.IsType<InvalidOperationException>(observation.Error).Message);
        Assert.Equal([null, null], probe.ResultsDuringTransaction);
        Assert.Equal(
            new SagaExecutionResult("announcing-order-saga", s_orderId, null, null, SagaOutcome.Faulted),
            observation.Result);
        Assert.Null(observation.CapturedState);
    }

    [Fact]
    public async Task Result_Should_NotExist_When_ConsumerIsNotASaga()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddEventHandler<OrderPlacedHandler>());

        // act
        var observation = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Null(observation.Error);
        Assert.False(observation.HasSagaFeature);
        Assert.Null(observation.Result);
    }

    private static async Task<ServiceProvider> CreateBusAsync(Probe probe, Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(probe);
        var builder = services.AddMessageBus();
        builder.ConfigureMessageBus(h => h.UseConsume(probe.CreateMiddleware()));
        configure(builder);
        services.AddInMemorySagas();
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        return provider;
    }

    private static async Task<Observation> PublishAsync<T>(ServiceProvider provider, Probe probe, T message)
        where T : notnull
    {
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(message, TestContext.Current.CancellationToken);
        return await probe.ReadAsync();
    }

    public sealed class OrderState : SagaStateBase;

    public sealed record OrderPlaced(Guid OrderId);

    public sealed record OrderConfirmed(Guid OrderId, bool Fail = false) : ICorrelatable
    {
        public Guid? CorrelationId => OrderId;
    }

    public sealed record OrderShipped(Guid OrderId) : ICorrelatable
    {
        public Guid? CorrelationId => OrderId;
    }

    public sealed record OrderAnnounced(Guid OrderId);

    public sealed class OrderSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(e => new OrderState { Id = e.OrderId })
                .TransitionTo("Placed");

            descriptor
                .During("Placed")
                .OnEvent<OrderConfirmed>()
                .Then((_, e) =>
                {
                    if (e.Fail)
                    {
                        throw new InvalidOperationException("The transition failed.");
                    }
                })
                .TransitionTo("Confirmed");

            descriptor.During("Confirmed").OnEvent<OrderShipped>().TransitionTo("Shipped");

            descriptor.Finally("Shipped");
        }
    }

    public sealed class IgnoringOrderSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor.OnMissingInstance(SagaMissingInstanceBehavior.Ignore);

            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(e => new OrderState { Id = e.OrderId })
                .TransitionTo("Placed");

            descriptor.During("Placed").OnEvent<OrderConfirmed>().TransitionTo("Confirmed");

            descriptor.Finally("Confirmed");
        }
    }

    public sealed class AnnouncingOrderSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(e => new OrderState { Id = e.OrderId })
                .Publish((context, state) =>
                {
                    context.Services.GetRequiredService<Probe>().RecordAnnouncement(context);
                    return new OrderAnnounced(state.Id);
                })
                .TransitionTo("Placed");

            descriptor.During("Placed").OnEvent<OrderConfirmed>().TransitionTo("Confirmed");

            descriptor.Finally("Confirmed");
        }
    }

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken) => default;
    }

    public sealed class FailingCommitStore(InMemorySagaStateStorage storage) : ISagaStore
    {
        private readonly InMemorySagaStore _inner = new(storage);

        public async Task<ISagaTransaction> StartTransactionAsync(CancellationToken cancellationToken)
            => new FailingCommitTransaction(await _inner.StartTransactionAsync(cancellationToken));

        public Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken)
            where T : SagaStateBase
            => _inner.SaveAsync(saga, state, cancellationToken);

        public Task DeleteAsync(Saga saga, Guid id, CancellationToken cancellationToken)
            => _inner.DeleteAsync(saga, id, cancellationToken);

        public Task<T?> LoadAsync<T>(Saga saga, Guid id, CancellationToken cancellationToken)
            => _inner.LoadAsync<T>(saga, id, cancellationToken);
    }

    private sealed class FailingCommitTransaction(ISagaTransaction inner) : ISagaTransaction
    {
        public Task CommitAsync(CancellationToken cancellationToken)
            => throw new InvalidOperationException("The commit failed.");

        public Task RollbackAsync(CancellationToken cancellationToken) => inner.RollbackAsync(cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    public sealed record Observation(
        bool HasSagaFeature,
        SagaExecutionResult? Result,
        string? CapturedState,
        Exception? Error);

    public sealed class Probe
    {
        private readonly Channel<Observation> _observations = Channel.CreateUnbounded<Observation>();
#if NET9_0_OR_GREATER
        private readonly Lock _lock = new();
#else
        private readonly object _lock = new();
#endif
        private readonly List<SagaExecutionResult?> _resultsDuringTransaction = [];
        private int _announcements;

        public int FailOnAnnouncement { get; init; }

        public SagaExecutionResult?[] ResultsDuringTransaction
        {
            get
            {
                lock (_lock)
                {
                    return [.. _resultsDuringTransaction];
                }
            }
        }

        public void RecordAnnouncement(IConsumeContext context)
        {
            lock (_lock)
            {
                _resultsDuringTransaction.Add(context.Features.Get<SagaFeature>()?.Result);
            }

            if (Interlocked.Increment(ref _announcements) == FailOnAnnouncement)
            {
                throw new InvalidOperationException("The announcement failed.");
            }
        }

        public async Task<Observation> ReadAsync()
            => await _observations.Reader
                .ReadAsync(TestContext.Current.CancellationToken)
                .AsTask()
                .WaitAsync(s_timeout, TestContext.Current.CancellationToken);

        public ConsumerMiddlewareConfiguration CreateMiddleware()
            => new(
                (_, next) => async context =>
                {
                    Exception? error = null;
                    try
                    {
                        await next(context);
                    }
                    catch (Exception ex)
                    {
                        error = ex;
                        throw;
                    }
                    finally
                    {
                        var feature = context.Features.Get<SagaFeature>();
                        _observations.Writer.TryWrite(
                            new Observation(
                                feature is not null,
                                feature?.Result,
                                feature?.CaptureState<OrderState>()?.State,
                                error));
                    }
                },
                "ObserveSagaResult");
    }
}
