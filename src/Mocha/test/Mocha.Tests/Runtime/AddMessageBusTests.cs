using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Mocha.Sagas;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class AddMessageBusTests
{
    [Fact]
    public void AddMessageBus_Should_RegisterDefaultServicesOnce_When_CalledTwice()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus();
        var afterFirstCall = services.ToArray();

        // act
        services.AddMessageBus();

        // assert
        Assert.Equal(afterFirstCall, services);
        Assert.Single(services, d => d.ServiceType == typeof(IMessagingRuntime));
        Assert.Single(services, d => d.ServiceType == typeof(IMessageBus));
        Assert.Single(services, d => d.ServiceType == typeof(MessagingRuntimeHostedService));
        Assert.Single(services, d => d.ServiceType == typeof(IHostedService));
        Assert.Single(services, d => d.ServiceType == typeof(DeferredResponseManager));
    }

    [Fact]
    public async Task AddMessageBus_Should_HostOneRuntime_When_CalledTwice()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>();
        services.AddMessageBus().AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var hosted = provider.GetServices<IHostedService>().OfType<MessagingRuntimeHostedService>();
        var workers = provider.GetMessagingHostedServices();

        // assert
        var runtime = Assert.Single(hosted);
        Assert.Collection(
            workers,
            worker => Assert.Same(runtime, worker),
            worker => Assert.Equal("InMemoryScheduledMessageWorker", worker.GetType().Name));
    }

    [Fact]
    public async Task AddMessageBus_Should_ConfigureTheSameBus_When_CalledTwice()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host(host => host.ServiceName("orders"))
            .AddEventHandler<OrderPlacedHandler>();
        services.AddMessageBus()
            .AddEventHandler<OrderShippedHandler>()
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal("orders", runtime.Host.ServiceName);
        Assert.Single(runtime.Transports);
        Assert.Single(runtime.Consumers, c => c.Identity == typeof(OrderPlacedHandler));
        Assert.Single(runtime.Consumers, c => c.Identity == typeof(OrderShippedHandler));
    }

    [Fact]
    public async Task AddMessageBus_Should_ApplyConfigurationInCallOrder_When_CalledTwice()
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddMessageBus()
            .Host(host =>
            {
                calls.Add("first");
                host.ServiceName("first");
            });
        services.AddMessageBus()
            .Host(host =>
            {
                calls.Add("second");
                host.ServiceName("second");
            })
            .AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(["first", "second"], calls);
        Assert.Equal("second", runtime.Host.ServiceName);
    }

    [Fact]
    public async Task AddMessageBus_Should_OrderByConfigurationCall_When_BuildersAreInterleaved()
    {
        // arrange
        var services = new ServiceCollection();
        var first = services.AddMessageBus();
        var second = services.AddMessageBus();
        second.Host(host => host.ServiceName("second"));
        first.Host(host => host.ServiceName("first"));
        second.AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Same(first.Services, second.Services);
        Assert.Equal(first.Name, second.Name);
        Assert.Equal("first", runtime.Host.ServiceName);
    }

    [Fact]
    public async Task AddMessageBus_Should_RegisterHandlerOnce_When_BothCallsAddIt()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>().AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        var consumer = Assert.Single(runtime.Consumers, c => c.Identity == typeof(OrderPlacedHandler));
        Assert.Single(runtime.Router.GetInboundByConsumer(consumer));
        Assert.Single(services, d => d.ServiceType == typeof(OrderPlacedHandler));
    }

    [Fact]
    public async Task AddMessageBus_Should_ApplyBothHandlerConfigurations_When_BothCallsConfigureTheHandler()
    {
        // arrange
        var calls = new List<string>();
        var services = new ServiceCollection();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>(d =>
        {
            calls.Add("first");
            d.Name("first");
        });
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>(d =>
        {
            calls.Add("second");
            d.Name("second");
        }).AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        var consumer = Assert.Single(runtime.Consumers, c => c.Identity == typeof(OrderPlacedHandler));
        Assert.Equal(["first", "second"], calls);
        Assert.Equal("second", consumer.Name);
    }

    [Fact]
    public async Task AddMessageBus_Should_DeliverEachMessage_When_BothCallsAddTheHandler()
    {
        // arrange
        var recorder = new Recorder();
        var services = new ServiceCollection();
        services.AddSingleton(recorder);
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>().AddInMemory();
        await using var provider = services.BuildServiceProvider();
        var runtime = provider.GetMessagingRuntime();
        await runtime.StartAsync(TestContext.Current.CancellationToken);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new OrderPlaced("1"), TestContext.Current.CancellationToken);
        await bus.PublishAsync(new OrderPlaced("2"), TestContext.Current.CancellationToken);
        await recorder.Second.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(["1", "2"], recorder.Orders);
    }

    [Fact]
    public async Task AddMessageBus_Should_AddTransportOfEachCall_When_BothCallsAddInMemory()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>().AddInMemory();
        services.AddMessageBus().AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(2, runtime.Transports.Length);
        Assert.Contains(runtime.Transports[0].ReceiveEndpoints, e => e.Kind == ReceiveEndpointKind.Default);
        Assert.DoesNotContain(runtime.Transports[1].ReceiveEndpoints, e => e.Kind == ReceiveEndpointKind.Default);
        Assert.Collection(
            provider.GetMessagingHostedServices(),
            worker => Assert.IsType<MessagingRuntimeHostedService>(worker),
            worker => Assert.Equal("InMemoryScheduledMessageWorker", worker.GetType().Name));
    }

    [Fact]
    public async Task AddMessageBus_Should_KeepReplacedDefaultService_When_CalledAgain()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory();
        services.Replace(ServiceDescriptor.Scoped<IMessageBus, ReplacementBus>());

        // act
        services.AddMessageBus().AddEventHandler<OrderPlacedHandler>();

        // assert
        await using var provider = services.BuildServiceProvider();
        await using var scope = provider.CreateAsyncScope();
        Assert.IsType<ReplacementBus>(scope.ServiceProvider.GetRequiredService<IMessageBus>());
        Assert.IsType<ReplacementBus>(Assert.Single(scope.ServiceProvider.GetServices<IMessageBus>()));
        Assert.Single(provider.GetMessagingRuntime().Consumers, c => c.Identity == typeof(OrderPlacedHandler));
    }

    [Fact]
    public async Task AddMessageBus_Should_KeepReplacedRuntime_When_CalledAgain()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddMessageBus().AddInMemory();
        var original = Assert.Single(services, d => d.ServiceType == typeof(IMessagingRuntime));
        var created = 0;
        services.Replace(ServiceDescriptor.Singleton(sp =>
        {
            created++;
            return (IMessagingRuntime)original.ImplementationFactory!(sp);
        }));

        // act
        services.AddMessageBus();

        // assert
        await using var provider = services.BuildServiceProvider();
        Assert.Single(provider.GetServices<IMessagingRuntime>());
        Assert.Equal(1, created);
    }

    [Fact]
    public async Task AddSaga_Should_RegisterOnce_When_DefaultRegistrationIsRepeated()
    {
        // arrange
        var services = new ServiceCollection();
        services.AddInMemorySagas();
        services.AddMessageBus().AddSaga<OrderSaga>().AddSaga<OrderSaga>().AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.IsType<OrderSaga>(Assert.Single(runtime.Consumers.OfType<SagaConsumer>()).Saga);
    }

    public sealed record OrderPlaced(string OrderId);

    public sealed record OrderShipped(string OrderId);

    public sealed class OrderPlacedHandler(IServiceProvider services) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            services.GetService<Recorder>()?.Record(message.OrderId);
            return default;
        }
    }

    public sealed class OrderShippedHandler : IEventHandler<OrderShipped>
    {
        public ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken) => default;
    }

    public sealed class OrderState : SagaStateBase;

    public sealed class OrderSaga : Saga<OrderState>
    {
        protected override void Configure(ISagaDescriptor<OrderState> descriptor)
        {
            descriptor
                .Initially()
                .OnEvent<OrderPlaced>()
                .StateFactory(_ => new OrderState())
                .TransitionTo("Placed");
            descriptor.During("Placed").OnEvent<OrderShipped>().TransitionTo("Shipped");
            descriptor.Finally("Shipped");
        }
    }

    private sealed class Recorder
    {
        private readonly Lock _lock = new();
        private readonly List<string> _orders = [];

        public TaskCompletionSource Second { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public string[] Orders
        {
            get
            {
                lock (_lock)
                {
                    return [.. _orders.Order(StringComparer.Ordinal)];
                }
            }
        }

        public void Record(string orderId)
        {
            lock (_lock)
            {
                _orders.Add(orderId);
                if (_orders.Count == 2)
                {
                    Second.TrySetResult();
                }
            }
        }
    }

    private sealed class ReplacementBus : IMessageBus
    {
        public ValueTask PublishAsync<T>(T message, CancellationToken cancellationToken)
            where T : notnull
            => default;

        public ValueTask PublishAsync<T>(T message, PublishOptions options, CancellationToken cancellationToken)
            where T : notnull
            => default;

        public ValueTask SendAsync<T>(T message, CancellationToken cancellationToken)
            where T : notnull
            => default;

        public ValueTask SendAsync<T>(T message, SendOptions options, CancellationToken cancellationToken)
            where T : notnull
            => default;

        public ValueTask<SchedulingResult> SchedulePublishAsync<T>(
            T message,
            DateTimeOffset scheduledTime,
            CancellationToken cancellationToken)
            where T : notnull
            => throw new NotSupportedException();

        public ValueTask<SchedulingResult> SchedulePublishAsync<T>(
            T message,
            DateTimeOffset scheduledTime,
            PublishOptions options,
            CancellationToken cancellationToken)
            where T : notnull
            => throw new NotSupportedException();

        public ValueTask<SchedulingResult> ScheduleSendAsync<T>(
            T message,
            DateTimeOffset scheduledTime,
            CancellationToken cancellationToken)
            where T : notnull
            => throw new NotSupportedException();

        public ValueTask<SchedulingResult> ScheduleSendAsync<T>(
            T message,
            DateTimeOffset scheduledTime,
            SendOptions options,
            CancellationToken cancellationToken)
            where T : notnull
            => throw new NotSupportedException();

        public ValueTask<bool> CancelScheduledMessageAsync(string token, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask<TResponse> RequestAsync<TResponse>(
            IEventRequest<TResponse> message,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask<TResponse> RequestAsync<TResponse>(
            IEventRequest<TResponse> message,
            SendOptions options,
            CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask RequestAsync(object message, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask RequestAsync(object message, SendOptions options, CancellationToken cancellationToken)
            => throw new NotSupportedException();

        public ValueTask ReplyAsync<TResponse>(
            TResponse response,
            ReplyOptions options,
            CancellationToken cancellationToken)
            where TResponse : notnull
            => default;
    }
}
