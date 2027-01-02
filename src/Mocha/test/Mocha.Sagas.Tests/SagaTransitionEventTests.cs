using System.Buffers;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Sagas.Tests;

public sealed class SagaTransitionEventTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);
    private static readonly Guid s_orderId = new("5d3a2f10-9d0b-4b7e-8f43-1c2a7e9b6d01");

    [Fact]
    public async Task Step_Should_BeReportedOnceInOrder_When_SagaRunsToItsFinalState()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));
        await PublishAsync(provider, probe, new ItemAdded(s_orderId, "book"));
        await PublishAsync(provider, probe, new OrderConfirmed(s_orderId));
        await PublishAsync(provider, probe, new OrderShipped(s_orderId));

        // assert
        Assert.Equal(
            [
                ("order-saga", s_orderId, "__Initial", "Placed", false),
                ("order-saga", s_orderId, "Placed", "Placed", false),
                ("order-saga", s_orderId, "Placed", "Confirmed", false),
                ("order-saga", s_orderId, "Confirmed", "Shipped", true)
            ],
            probe.Steps.Select(s => (s.SagaName, s.SagaId, s.From, s.To, s.IsRemoved)));
    }

    [Fact]
    public async Task Step_Should_CarryTheSagaAttempt_When_SagaIsCreated()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        var step = Assert.Single(probe.Steps);
        Assert.True(step.HasConsumeContext);
        Assert.Equal(typeof(OrderSaga), step.Consumer);
        Assert.Equal(1, step.Attempt);
        Assert.Equal(typeof(OrderState), step.StateType);
    }

    [Fact]
    public async Task CopyState_Should_ReturnDetachedStates_When_TheSagaChangesItsStateLater()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));
        await PublishAsync(provider, probe, new ItemAdded(s_orderId, "book"));
        await PublishAsync(provider, probe, new OrderConfirmed(s_orderId));
        await PublishAsync(provider, probe, new OrderShipped(s_orderId));
        foreach (var live in probe.LiveStates)
        {
            live.State = "Changed";
            live.Items.Add("pen");
        }

        // assert
        Assert.Equal(
            ["Placed:", "Placed:book", "Confirmed:book", "Shipped:book"],
            probe.Steps.Select(s => $"{s.Copy.State}:{string.Join(',', s.Copy.Items)}"));
    }

    [Fact]
    public async Task CopyState_Should_ReturnTheStateType_When_SerializerReadsTheTypeArgument()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<CustomOrderSaga>());

        // act
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        var step = Assert.Single(probe.Steps);
        Assert.Equal(s_orderId, step.Copy.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Step_Should_BeReportedBeforeTheMessageIsSent_When_SagaPublishes(bool sendFails)
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(
            probe,
            b =>
            {
                b.AddSaga<AnnouncingOrderSaga>();
                b.ConfigureMessageBus(h => h.UseDispatch(new DispatchMiddlewareConfiguration(
                    (_, next) => context =>
                    {
                        if (context.Message is not OrderAnnounced)
                        {
                            return next(context);
                        }

                        probe.Log.Enqueue("send OrderAnnounced");

                        return sendFails
                            ? throw new InvalidOperationException("The dispatch failed.")
                            : next(context);
                    },
                    "ObserveAnnouncement")));
            });

        // act
        var end = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Equal(
            sendFails
                ? MessageDeliveryKind.AttemptFailed
                : MessageDeliveryKind.AttemptSucceeded,
            end);
        Assert.Equal(["step __Initial to Placed", "send OrderAnnounced"], probe.Log);
    }

    [Fact]
    public async Task Step_Should_NotBeReported_When_TheTransitionThrows()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // act
        var end = await PublishAsync(provider, probe, new OrderConfirmed(s_orderId, Fail: true));

        // assert
        Assert.Equal(MessageDeliveryKind.AttemptFailed, end);
        Assert.Equal(["step __Initial to Placed"], probe.Log);
    }

    [Fact]
    public async Task Step_Should_NotBeReported_When_TheCommitFails()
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

        // act
        var end = await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.Equal(MessageDeliveryKind.AttemptFailed, end);
        Assert.Empty(probe.Log);
    }

    [Fact]
    public async Task Step_Should_NotBeReported_When_TheEventIsIgnored()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        var end = await PublishAsync(provider, probe, new ItemAdded(s_orderId, "book"));

        // assert
        Assert.Equal(MessageDeliveryKind.AttemptSucceeded, end);
        Assert.Empty(probe.Log);
    }

    [Fact]
    public async Task IsCommitted_Should_BeTrue_When_TheStoreCommitsItsOwnTransaction()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(probe, b => b.AddSaga<OrderSaga>());

        // act
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.True(Assert.Single(probe.Steps).IsCommitted);
    }

    [Fact]
    public async Task IsCommitted_Should_BeFalse_When_TheStoreJoinsAnOpenTransaction()
    {
        // arrange
        var probe = new Probe();
        await using var provider = await CreateBusAsync(
            probe,
            b =>
            {
                b.Services.AddScoped<ISagaStore, EnclosedSagaStore>();
                b.AddSaga<OrderSaga>();
            });

        // act
        await PublishAsync(provider, probe, new OrderPlaced(s_orderId));

        // assert
        Assert.False(Assert.Single(probe.Steps).IsCommitted);
    }

    private static async Task<ServiceProvider> CreateBusAsync(
        Probe probe,
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(probe);
        var builder = services.AddMessageBus().AddDiagnosticEventListener(new StepObserver(probe));
        configure(builder);
        services.AddInMemorySagas();
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        return provider;
    }

    // Returns how the attempt of the saga ended. The saga reports its step before that.
    private static async Task<MessageDeliveryKind> PublishAsync<T>(
        ServiceProvider provider,
        Probe probe,
        T message)
        where T : notnull
    {
        var ct = TestContext.Current.CancellationToken;
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await bus.PublishAsync(message, ct);
        return await probe.Ends.Reader.ReadAsync(ct).AsTask().WaitAsync(s_timeout, ct);
    }

    public sealed class OrderState : SagaStateBase
    {
        public List<string> Items { get; set; } = [];
    }

    public sealed record OrderPlaced(Guid OrderId);

    public sealed record ItemAdded(Guid OrderId, string Item) : ICorrelatable
    {
        public Guid? CorrelationId => OrderId;
    }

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
            descriptor.OnMissingInstance(SagaMissingInstanceBehavior.Ignore);

            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(e => new OrderState { Id = e.OrderId })
                .TransitionTo("Placed");

            descriptor
                .During("Placed")
                .OnEvent<ItemAdded>()
                .Then((state, e) => state.Items.Add(e.Item))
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

        // Keeps the state object that the saga works on, so that a test can change it later.
        protected override async Task OnHandleTransitionAsync<TEvent>(
            OrderState state,
            TEvent @event,
            IConsumeContext context)
        {
            context.Services.GetRequiredService<Probe>().LiveStates.Enqueue(state);
            await base.OnHandleTransitionAsync(state, @event, context);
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
                .Publish((_, state) => new OrderAnnounced(state.Id))
                .TransitionTo("Placed");

            descriptor.During("Placed").OnEvent<OrderConfirmed>().TransitionTo("Confirmed");

            descriptor.Finally("Confirmed");
        }
    }

    public sealed class CustomOrderSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor.Serializer(_ => new TypeArgumentSerializer());

            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(e => new OrderState { Id = e.OrderId })
                .TransitionTo("Placed");

            descriptor.During("Placed").OnEvent<OrderConfirmed>().TransitionTo("Confirmed");

            descriptor.Finally("Confirmed");
        }
    }

    // Writes the runtime type and reads the type that the caller names.
    private sealed class TypeArgumentSerializer : ISagaStateSerializer
    {
        public void Serialize<T>(T message, IBufferWriter<byte> writer)
            => Serialize((object)message!, writer);

        public void Serialize(object message, IBufferWriter<byte> writer)
        {
            using var jsonWriter = new Utf8JsonWriter(writer);
            JsonSerializer.Serialize(jsonWriter, message, message.GetType());
        }

        public T? Deserialize<T>(ReadOnlyMemory<byte> body)
            => JsonSerializer.Deserialize<T>(body.Span);

        public object? Deserialize(ReadOnlyMemory<byte> body)
            => JsonSerializer.Deserialize<OrderState>(body.Span);
    }

    public sealed class FailingCommitStore(InMemorySagaStateStorage storage) : ISagaStore
    {
        private readonly InMemorySagaStore _inner = new(storage);

        public async Task<ISagaTransaction> StartTransactionAsync(
            CancellationToken cancellationToken)
            => new FailingCommitTransaction(
                await _inner.StartTransactionAsync(cancellationToken));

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

        public Task RollbackAsync(CancellationToken cancellationToken)
            => inner.RollbackAsync(cancellationToken);

        public ValueTask DisposeAsync() => inner.DisposeAsync();
    }

    // The application has a transaction open when the saga asks for one.
    public sealed class EnclosedSagaStore(InMemorySagaStateStorage storage) : ISagaStore
    {
        private readonly InMemorySagaStore _inner = new(storage);

        public async Task<ISagaTransaction> StartTransactionAsync(
            CancellationToken cancellationToken)
        {
            await _inner.StartTransactionAsync(cancellationToken);
            return await _inner.StartTransactionAsync(cancellationToken);
        }

        public Task SaveAsync<T>(Saga saga, T state, CancellationToken cancellationToken)
            where T : SagaStateBase
            => _inner.SaveAsync(saga, state, cancellationToken);

        public Task DeleteAsync(Saga saga, Guid id, CancellationToken cancellationToken)
            => _inner.DeleteAsync(saga, id, cancellationToken);

        public Task<T?> LoadAsync<T>(Saga saga, Guid id, CancellationToken cancellationToken)
            => _inner.LoadAsync<T>(saga, id, cancellationToken);
    }

    public sealed record ReportedStep(
        string SagaName,
        Guid SagaId,
        string From,
        string To,
        bool IsRemoved,
        bool IsCommitted,
        Type StateType,
        OrderState Copy,
        bool HasConsumeContext,
        Type? Consumer,
        int? Attempt);

    public sealed class Probe
    {
        public ConcurrentQueue<ReportedStep> Steps { get; } = new();

        public ConcurrentQueue<OrderState> LiveStates { get; } = new();

        // The steps and what a test records next to them, in the order they happened.
        public ConcurrentQueue<string> Log { get; } = new();

        public Channel<MessageDeliveryKind> Ends { get; } =
            Channel.CreateUnbounded<MessageDeliveryKind>();
    }

    private sealed class StepObserver(Probe probe)
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind
                is MessageDeliveryKind.AttemptSucceeded
                or MessageDeliveryKind.AttemptFailed)
            {
                probe.Ends.Writer.TryWrite(delivery.Kind);
            }

            if (delivery.Kind != MessageDeliveryKind.SagaTransitioned)
            {
                return;
            }

            var step = delivery.SagaStep!;
            probe.Log.Enqueue($"step {step.From} to {step.To}");
            probe.Steps.Enqueue(
                new ReportedStep(
                    step.SagaName,
                    step.SagaId,
                    step.From,
                    step.To,
                    step.IsRemoved,
                    step.IsCommitted,
                    step.StateType,
                    (OrderState)step.CopyState(),
                    delivery.Context is IConsumeContext,
                    delivery.Consumer?.Identity,
                    delivery.Attempt));
        }
    }
}
