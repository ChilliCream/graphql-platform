using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Testing;

/// <summary>
/// Registers delegate handlers on a real message bus for integration tests.
/// </summary>
public static class TestHandlerExtensions
{
    /// <summary>Subscribes a synchronous callback as an independent consumer.</summary>
    public static IMessageBusHostBuilder AddEventHandler<TEvent>(
        this IMessageBusHostBuilder builder,
        Action<TEvent> handler,
        string? name = null)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(handler);
        return builder.AddEventHandler<TEvent>((message, _) =>
        {
            handler(message);
            return Task.CompletedTask;
        }, name);
    }

    /// <summary>Subscribes an asynchronous callback as an independent consumer.</summary>
    public static IMessageBusHostBuilder AddEventHandler<TEvent>(
        this IMessageBusHostBuilder builder,
        Func<TEvent, Task> handler,
        string? name = null)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(handler);
        return builder.AddEventHandler<TEvent>((message, _) => handler(message), name);
    }

    /// <summary>Subscribes an asynchronous callback as an independent consumer.</summary>
    public static IMessageBusHostBuilder AddEventHandler<TEvent>(
        this IMessageBusHostBuilder builder,
        Func<TEvent, CancellationToken, Task> handler,
        string? name = null)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        var registry = GetRegistry(builder);
        var identity = registry.NextIdentity();
        var unnamed = name is null ? registry.NextUnnamed(typeof(TEvent)) : 0;
        return AddPeer<TEvent, EventPeer<TEvent>>(
            builder,
            () => new EventPeer<TEvent>(identity, handler),
            name,
            unnamed == 0 ? string.Empty : (unnamed + 1).ToString(CultureInfo.InvariantCulture));
    }

    /// <summary>
    /// Responds to requests with a synchronous callback. The last registered callback wins.
    /// </summary>
    public static IMessageBusHostBuilder AddRequestHandler<TRequest, TResponse>(
        this IMessageBusHostBuilder builder,
        Func<TRequest, TResponse> handler,
        string? name = null)
        where TRequest : IEventRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(handler);
        return builder.AddRequestHandler<TRequest, TResponse>(
            (message, _) => Task.FromResult(handler(message)), name);
    }

    /// <summary>
    /// Responds to requests with an asynchronous callback. The last registered callback wins.
    /// </summary>
    public static IMessageBusHostBuilder AddRequestHandler<TRequest, TResponse>(
        this IMessageBusHostBuilder builder,
        Func<TRequest, CancellationToken, Task<TResponse>> handler,
        string? name = null)
        where TRequest : IEventRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        builder.Services.AddSingleton(new Responder<TRequest, TResponse>(handler));
        return AddPeer<TRequest, Responder<TRequest, TResponse>>(
            builder,
            ConsumerFactory.Request<Responder<TRequest, TResponse>, TRequest, TResponse>,
            name,
            string.Empty);
    }

    /// <summary>
    /// Handles commands without a response payload. The last registered callback wins.
    /// </summary>
    public static IMessageBusHostBuilder AddRequestHandler<TRequest>(
        this IMessageBusHostBuilder builder,
        Func<TRequest, CancellationToken, Task> handler,
        string? name = null)
        where TRequest : notnull
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        builder.Services.AddSingleton(new Responder<TRequest>(handler));
        return AddPeer<TRequest, Responder<TRequest>>(
            builder,
            ConsumerFactory.Send<Responder<TRequest>, TRequest>,
            name,
            string.Empty);
    }

    private static IMessageBusHostBuilder AddPeer<TMessage, THandler>(
        IMessageBusHostBuilder builder,
        Func<Consumer> factory,
        string? name,
        string suffix)
    {
        GetRegistry(builder);
        return builder.AddConsumer(factory, descriptor =>
        {
            var context = descriptor.Extend().Context;
            var identity = context.Naming.GetMessageIdentity(typeof(TMessage));
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)), 0, 6);
            var role = typeof(THandler).Name.Split('`')[0];
            descriptor.Name(
                name ?? $"Test{typeof(TMessage).Name.Split('`')[0]}{role}{key}{suffix}");
        });
    }

    private static PeerRegistry GetRegistry(IMessageBusHostBuilder builder)
    {
        if (builder.Services.FirstOrDefault(s => s.ServiceType == typeof(PeerRegistry))
            ?.ImplementationInstance is PeerRegistry existing)
        {
            return existing;
        }

        var registry = new PeerRegistry();
        builder.Services.AddSingleton(registry);
        builder.AddConvention(registry.Convention);
        return registry;
    }

    private interface ITestPeer;

    private sealed class PeerRegistry
    {
        private readonly Dictionary<Type, int> _unnamed = [];
        private Type _last = typeof(FirstPeer);
        private int _count;

        public PeerConvention Convention { get; } = new();

        public Type NextIdentity()
        {
            if (_count++ > 0)
            {
                _last = typeof(NextPeer<>).MakeGenericType(_last);
            }

            return _last;
        }

        public int NextUnnamed(Type message)
        {
            _unnamed.TryGetValue(message, out var count);
            _unnamed[message] = count + 1;
            return count;
        }
    }

    private sealed class FirstPeer : ITestPeer;

    private sealed class NextPeer<TPrevious> : ITestPeer;

    private sealed class EventPeer<TEvent>(
        Type identity,
        Func<TEvent, CancellationToken, Task> handler)
        : Consumer(identity)
    {
        protected override void Configure(IConsumerDescriptor descriptor)
            => descriptor.AddRoute(
                r => r.MessageType(typeof(TEvent)).Kind(InboundRouteKind.Subscribe));

        protected override async ValueTask ConsumeAsync(IConsumeContext context)
            => await handler(context.GetMessage<TEvent>()!, context.CancellationToken)
                .ConfigureAwait(false);
    }

    private sealed class PeerConvention : IConfigurationConvention<InboundRouteConfiguration>
    {
        public void Configure(IMessagingConfigurationContext context, InboundRouteConfiguration configuration)
        {
            if (configuration.Consumer is not { } consumer)
            {
                return;
            }

            foreach (var route in context.Router.InboundRoutes)
            {
                if (route.Consumer is not { } other || other == consumer
                    || (!typeof(ITestPeer).IsAssignableFrom(other.Identity)
                        && !typeof(ITestPeer).IsAssignableFrom(consumer.Identity)))
                {
                    continue;
                }

                if (consumer.Name == other.Name)
                {
                    throw ThrowHelper.DuplicatePeer(consumer.Name);
                }

                var message = configuration.MessageType?.RuntimeType ?? configuration.MessageRuntimeType;
                if (configuration.Kind is InboundRouteKind.Request or InboundRouteKind.Send
                    && route.Kind is InboundRouteKind.Request or InboundRouteKind.Send
                    && message is not null && route.MessageType?.RuntimeType == message)
                {
                    throw ThrowHelper.AmbiguousResponder(message);
                }
            }
        }
    }

    private sealed class Responder<TRequest, TResponse>(
        Func<TRequest, CancellationToken, Task<TResponse>> handler)
        : IEventRequestHandler<TRequest, TResponse>, ITestPeer
        where TRequest : IEventRequest<TResponse>
    {
        public ValueTask<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken)
            => new(handler(request, cancellationToken));
    }

    private sealed class Responder<TRequest>(Func<TRequest, CancellationToken, Task> handler)
        : IEventRequestHandler<TRequest>, ITestPeer
        where TRequest : notnull
    {
        public ValueTask HandleAsync(TRequest request, CancellationToken cancellationToken)
            => new(handler(request, cancellationToken));
    }
}
