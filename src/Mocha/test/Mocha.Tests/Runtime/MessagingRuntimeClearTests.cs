using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Mocha.Transport.InMemory;
using static Mocha.MessageDeliveryKind;

namespace Mocha.Tests;

public sealed class MessagingRuntimeClearTests
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ClearMessagesAsync_Should_AcknowledgeDelivery_When_HandlerWaitsOnItsToken()
    {
        // arrange
        var handler = new HandlerProbe();
        var deliveries = new DeliveryRecorder();
        await using var provider = await StartAsync(
            handler,
            b => b.AddEventHandler<WaitingHandler>()
                .AddResilience(p => p.On<Exception>().Redeliver([TimeSpan.FromHours(1)])),
            s => s.AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);

        // act
        await ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.True(handler.Token.IsCancellationRequested);
        Assert.Equal(
            [Acknowledged],
            deliveries.Of(Acknowledged, Released, Redelivered, DeadLettered, Faulted, SettlementSkipped)
                .Select(fact => fact.Kind));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_WaitUntilCancelled_When_HandlerIgnoresItsToken()
    {
        // arrange
        var handler = new HandlerProbe();
        await using var provider = await StartAsync(handler, b => b.AddEventHandler<IgnoringHandler>());
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);
        using var cancellation = new CancellationTokenSource();

        // act
        var clear = ClearAsync(provider, cancellation.Token);
        await handler.Cancelled.Task.WaitAsync(s_timeout, TestToken);
        var waited = !clear.IsCompleted;
        await cancellation.CancelAsync();
        var error = await Record.ExceptionAsync(() => clear.WaitAsync(s_timeout, TestToken));
        handler.Release.SetResult();
        await PublishAsync(provider);
        await handler.WaitForStartsAsync(2);

        // assert
        Assert.True(waited);
        Assert.IsType<OperationCanceledException>(error, exactMatch: false);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_EmptyTheQueue_When_CancellationCallbackThrows()
    {
        // arrange
        var handler = new HandlerProbe();
        var deliveries = new DeliveryRecorder();
        await using var provider = await StartAsync(
            handler,
            b => b.AddEventHandler<ThrowingCallbackHandler>(),
            s => s.AddSingleton<IMessagingDiagnosticEventListener>(deliveries).AddFakeLogging(),
            t => t.Endpoint("tickets").Handler<ThrowingCallbackHandler>().MaxConcurrency(1));
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);
        await PublishAsync(provider);

        // act
        await ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.True(handler.Ended);
        // Both messages have ended, and the queued one did not reach the handler.
        Assert.Equal((1, 2), (handler.Starts, deliveries.Of(Acknowledged, SettlementSkipped).Count));
        var error = Assert.Single(
            provider.GetFakeLogCollector().GetSnapshot(),
            record => record.Level == LogLevel.Error);
        Assert.Equal(
            "A cancellation callback of a handler failed while the messages of the bus were cleared.",
            error.Message);
        Assert.Equal("callback failed", error.Exception?.GetBaseException().Message);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_MakeNoFurtherAttempt_When_RetryWaits()
    {
        // arrange
        var time = new FakeTimeProvider();
        var handler = new HandlerProbe();
        var deliveries = new DeliveryRecorder();
        await using var provider = await StartAsync(
            handler,
            b => b.AddEventHandler<FailingHandler>()
                .AddResilience(p => p.On<Exception>().Retry([TimeSpan.FromMinutes(1)])),
            s => s.AddSingleton<TimeProvider>(time)
                .AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(provider);
        await deliveries.WaitAsync(Retrying, 1, TestToken);

        // act
        await ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken);
        time.Advance(TimeSpan.FromMinutes(2));

        // assert
        Assert.Equal(1, handler.Starts);
        Assert.Equal(
            [Acknowledged],
            deliveries.Of(Acknowledged, DeadLettered, RetriesExhausted).Select(fact => fact.Kind));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_EndDelivery_When_BatchCollects()
    {
        // arrange
        var handler = new HandlerProbe();
        var deliveries = new DeliveryRecorder();
        var collected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var signal = new ReceiveMiddlewareConfiguration(
            (_, next) => async context =>
            {
                // the batch consumer has buffered the message once the call has returned its task
                var pending = next(context);
                collected.TrySetResult();
                await pending;
            },
            "Signal");
        await using var provider = await StartAsync(
            handler,
            b => b.AddBatchHandler<WaitingBatchHandler>(o => o.BatchTimeout = TimeSpan.FromHours(1))
                .ConfigureMessageBus(bus => bus.UseReceive(signal)),
            s => s.AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(provider);
        await collected.Task.WaitAsync(s_timeout, TestToken);

        // act
        await ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal(0, handler.Starts);
        Assert.Equal(
            [Acknowledged],
            deliveries.Of(Acknowledged, DeadLettered, Faulted).Select(fact => fact.Kind));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_EndDelivery_When_BatchHandlerRuns()
    {
        // arrange
        var handler = new HandlerProbe();
        var deliveries = new DeliveryRecorder();
        await using var provider = await StartAsync(
            handler,
            b => b.AddBatchHandler<WaitingBatchHandler>(o => o.MaxBatchSize = 1),
            s => s.AddSingleton<IMessagingDiagnosticEventListener>(deliveries));
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);

        // act
        await ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.True(handler.Token.IsCancellationRequested);
        Assert.Equal(
            [Acknowledged],
            deliveries.Of(Acknowledged, DeadLettered, Faulted).Select(fact => fact.Kind));
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ClearStoresByOrder_When_HandlersHaveEnded()
    {
        // arrange
        var handler = new HandlerProbe();
        var cleared = new ConcurrentQueue<(int Order, bool HandlerEnded)>();
        await using var provider = await StartAsync(
            handler,
            b => b.AddEventHandler<IgnoringHandler>(),
            s => s.AddSingleton<IPendingMessageStore>(new RecordingStore(2, handler, cleared))
                .AddSingleton<IPendingMessageStore>(new RecordingStore(1, handler, cleared)));
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);
        // A cancelled call leaves the handler running and already cancelled, so the next call has
        // nothing to cancel and reaches the stores at once unless it waits for the handler.
        using var cancellation = new CancellationTokenSource();
        var cancelled = ClearAsync(provider, cancellation.Token);
        await handler.Cancelled.Task.WaitAsync(s_timeout, TestToken);
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => cancelled.WaitAsync(s_timeout, TestToken));

        // act
        var clear = ClearAsync(provider, TestToken);
        handler.Release.SetResult();
        await clear.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal([(1, true), (2, true)], cleared);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ClearStoresOnly_When_TransportIsNotStarted()
    {
        // arrange
        var handler = new HandlerProbe();
        var cleared = new ConcurrentQueue<(int Order, bool HandlerEnded)>();
        var services = new ServiceCollection()
            .AddSingleton<IPendingMessageStore>(new RecordingStore(1, handler, cleared));
        var builder = services.AddMessageBus();
        builder.ConfigureMessageBus(bus => bus.AddTransport(new UnclearableTransport(handler)));
        await using var provider = services.BuildServiceProvider();

        // act
        await ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal([(1, false)], cleared);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ThrowBeforeCancelling_When_TransportCannotClear()
    {
        // arrange
        var handler = new HandlerProbe();
        var transport = new UnclearableTransport(handler);
        await using var provider = await StartAsync(
            handler,
            b => b.AddEventHandler<WaitingHandler>()
                .ConfigureMessageBus(bus => bus.AddTransport(transport)));
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);

        // act
        var error = await Assert.ThrowsAsync<NotSupportedException>(
            () => ClearAsync(provider, TestToken).WaitAsync(s_timeout, TestToken));

        // assert
        Assert.Equal("The transport 'unclearable' cannot empty its queues.", error.Message);
        Assert.False(handler.Token.IsCancellationRequested);
        Assert.Empty(transport.Clears);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_ClearTransportOnce_When_HandlersHaveEnded()
    {
        // arrange
        var handler = new HandlerProbe();
        var transport = new ClearableTransport(handler);
        await using var provider = await StartAsync(
            handler,
            b => b.AddEventHandler<IgnoringHandler>()
                .ConfigureMessageBus(bus => bus.AddTransport(transport)));
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);

        // act
        var clear = ClearAsync(provider, TestToken);
        await handler.Cancelled.Task.WaitAsync(s_timeout, TestToken);
        handler.Release.SetResult();
        await clear.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal([true], transport.Clears);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_RunAfterTheFirst_When_CalledTwiceAtOnce()
    {
        // arrange
        var store = new BlockingStore();
        await using var provider = await StartAsync(
            new HandlerProbe(),
            b => b.AddEventHandler<WaitingHandler>(),
            s => s.AddSingleton<IPendingMessageStore>(store));
        var first = ClearAsync(provider, TestToken);
        await store.Entered.Task.WaitAsync(s_timeout, TestToken);

        // act
        var second = ClearAsync(provider, TestToken);
        var entered = store.Clears;
        store.Release.SetResult();
        await Task.WhenAll(first, second).WaitAsync(s_timeout, TestToken);

        // assert
        Assert.Equal(1, entered);
        Assert.Equal(2, store.Clears);
    }

    [Fact]
    public async Task ClearMessagesAsync_Should_Complete_When_RuntimeStopsDuringTheCall()
    {
        // arrange
        var handler = new HandlerProbe();
        await using var provider = await StartAsync(handler, b => b.AddEventHandler<IgnoringHandler>());
        await PublishAsync(provider);
        await handler.Started.Task.WaitAsync(s_timeout, TestToken);
        var clear = ClearAsync(provider, TestToken);
        await handler.Cancelled.Task.WaitAsync(s_timeout, TestToken);

        // act
        await provider.GetMessagingRuntime().DisposeAsync().AsTask().WaitAsync(s_timeout, TestToken);
        var waited = !clear.IsCompleted;
        handler.Release.SetResult();
        await clear.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.True(waited);
    }

    [Fact]
    public async Task ExecuteAsync_Should_NotStartDelivery_When_RuntimeClears()
    {
        // arrange
        var store = new BlockingStore();
        await using var provider = await StartAsync(
            new HandlerProbe(),
            b => b.AddEventHandler<WaitingHandler>(),
            s => s.AddSingleton<IPendingMessageStore>(store));
        var endpoint = GetDefaultEndpoint(provider);
        var clear = ClearAsync(provider, TestToken);
        await store.Entered.Task.WaitAsync(s_timeout, TestToken);
        var configured = false;

        // act
        await endpoint.ExecuteAsync<object?>((_, _) => configured = true, null, TestToken);
        store.Release.SetResult();
        await clear.WaitAsync(s_timeout, TestToken);

        // assert
        Assert.False(configured);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Throw_When_TransportTokenIsCancelledDuringTheCall()
    {
        // arrange
        var handler = new HandlerProbe();
        await using var provider = await StartAsync(handler, b => b.AddEventHandler<IgnoringHandler>());
        var endpoint = GetDefaultEndpoint(provider);
        using var transport = new CancellationTokenSource();
        var failure = new InvalidOperationException("receive failed");
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivery = Task.Run(
            () => endpoint
                .ExecuteAsync<object?>(
                    (_, _) =>
                    {
                        entered.SetResult();
                        release.Task.Wait(s_timeout);
                        throw failure;
                    },
                    null,
                    transport.Token)
                .AsTask(),
            TestToken);
        await entered.Task.WaitAsync(s_timeout, TestToken);
        var clear = ClearAsync(provider, TestToken);

        // act
        await transport.CancelAsync();
        release.SetResult();

        // assert
        var error = await Assert.ThrowsAsync<InvalidOperationException>(
            () => delivery.WaitAsync(s_timeout, TestToken));
        Assert.Same(failure, error);
        await clear.WaitAsync(s_timeout, TestToken);
    }

    private static ReceiveEndpoint GetDefaultEndpoint(IServiceProvider provider)
        => provider
            .GetMessagingRuntime()
            .Transports.Single()
            .ReceiveEndpoints.Single(e => e.Kind == ReceiveEndpointKind.Default);

    private static Task ClearAsync(IServiceProvider provider, CancellationToken cancellationToken)
        => provider.GetMessagingRuntime().ClearMessagesAsync(cancellationToken).AsTask();

    private static async Task<ServiceProvider> StartAsync(
        HandlerProbe handler,
        Action<IMessageBusHostBuilder> configure,
        Action<IServiceCollection>? configureServices = null,
        Action<IInMemoryMessagingTransportDescriptor>? configureTransport = null)
    {
        var services = new ServiceCollection().AddSingleton(handler);
        configureServices?.Invoke(services);
        var builder = services.AddMessageBus();
        configure(builder);
        builder.AddInMemory(t => configureTransport?.Invoke(t));
        var provider = services.BuildServiceProvider();
        await provider.GetMessagingRuntime().StartAsync(TestToken);
        return provider;
    }

    private static async Task PublishAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        await scope.ServiceProvider
            .GetRequiredService<IMessageBus>()
            .PublishAsync(new Ticket(1), TestToken);
    }

    public sealed record Ticket(int Id);

    public sealed class HandlerProbe
    {
        private readonly SemaphoreSlim _started = new(0);
        private int _starts;

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public CancellationToken Token { get; private set; }

        public bool Ended { get; set; }

        public int Starts => _starts;

        public void Start(CancellationToken cancellationToken)
        {
            Token = cancellationToken;
            Interlocked.Increment(ref _starts);
            _started.Release();
            Started.TrySetResult();
        }

        public async Task WaitForStartsAsync(int count)
        {
            for (var i = 0; i < count; i++)
            {
                Assert.True(await _started.WaitAsync(s_timeout, TestToken));
            }
        }
    }

    public sealed class WaitingHandler(HandlerProbe probe) : IEventHandler<Ticket>
    {
        public async ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
        {
            probe.Start(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    public sealed class IgnoringHandler(HandlerProbe probe) : IEventHandler<Ticket>
    {
        public async ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
        {
            await using var registration = cancellationToken.Register(() => probe.Cancelled.TrySetResult());
            probe.Start(cancellationToken);
            await probe.Release.Task;
            probe.Ended = true;
        }
    }

    public sealed class ThrowingCallbackHandler(HandlerProbe probe) : IEventHandler<Ticket>
    {
        public async ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
        {
            var wait = Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            // Callbacks run last registered first, so this one runs before the wait ends.
            await using var registration = cancellationToken.Register(
                static () => throw new InvalidOperationException("callback failed"));
            probe.Start(cancellationToken);

            try
            {
                await wait;
            }
            finally
            {
                probe.Ended = true;
            }
        }
    }

    public sealed class FailingHandler(HandlerProbe probe) : IEventHandler<Ticket>
    {
        public ValueTask HandleAsync(Ticket message, CancellationToken cancellationToken)
        {
            probe.Start(cancellationToken);
            throw new InvalidOperationException("handler failed");
        }
    }

    public sealed class WaitingBatchHandler(HandlerProbe probe) : IBatchEventHandler<Ticket>
    {
        public async ValueTask HandleAsync(IMessageBatch<Ticket> batch, CancellationToken cancellationToken)
        {
            probe.Start(cancellationToken);
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
        }
    }

    private sealed class RecordingStore(
        int order,
        HandlerProbe handler,
        ConcurrentQueue<(int Order, bool HandlerEnded)> cleared) : IPendingMessageStore
    {
        public int Order => order;

        public ValueTask ClearAsync(CancellationToken cancellationToken)
        {
            cleared.Enqueue((order, handler.Ended));
            return ValueTask.CompletedTask;
        }
    }

    private sealed class BlockingStore : IPendingMessageStore
    {
        private int _clears;

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public int Clears => _clears;

        public int Order => 0;

        public async ValueTask ClearAsync(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref _clears);
            Entered.TrySetResult();
            await Release.Task.WaitAsync(cancellationToken);
        }
    }

    private class UnclearableTransport : MessagingTransport
    {
        private readonly HandlerProbe _handler;

        public UnclearableTransport(HandlerProbe handler)
        {
            _handler = handler;
            Topology = new UnclearableTopology(this);
        }

        public override MessagingTopology Topology { get; }

        /// <summary>
        /// Whether the handler had ended, for each call of <see cref="ClearMessagesAsync"/>.
        /// </summary>
        public ConcurrentQueue<bool> Clears { get; } = new();

        public override ValueTask ClearMessagesAsync(CancellationToken cancellationToken)
        {
            Clears.Enqueue(_handler.Ended);
            return ValueTask.CompletedTask;
        }

        public override bool TryGetDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint)
        {
            endpoint = null;
            return false;
        }

        protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context)
            => new UnclearableTransportConfiguration
            {
                Name = "unclearable",
                Schema = "unclearable",
                RoutingStrategyFactory = static _ => new UnclearableRoutingStrategy()
            };

        protected override ReceiveEndpoint CreateReceiveEndpoint() => throw new NotSupportedException();

        protected override DispatchEndpoint CreateDispatchEndpoint() => throw new NotSupportedException();
    }

    private sealed class ClearableTransport(HandlerProbe handler) : UnclearableTransport(handler)
    {
        public override bool CanClearMessages => true;
    }

    private sealed class UnclearableTransportConfiguration : MessagingTransportConfiguration;

    private sealed class UnclearableTopology(MessagingTransport transport)
        : MessagingTopology(transport, new Uri("unclearable:///"));

    private sealed class UnclearableRoutingStrategy : RoutingStrategy
    {
        public override void DiscoverEndpoints(IMessagingSetupContext context) { }

        public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            OutboundRoute route)
            => null;

        public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            Uri address)
            => null;

        public override ReceiveEndpointConfiguration? CreateEndpointConfiguration(
            IMessagingConfigurationContext context,
            InboundRoute route)
            => null;
    }
}
