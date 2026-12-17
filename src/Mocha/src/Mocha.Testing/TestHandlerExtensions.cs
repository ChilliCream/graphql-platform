using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mocha.Testing;

/// <summary>
/// Registers delegate handlers on a real message bus for integration tests.
/// </summary>
public static class TestHandlerExtensions
{
    /// <summary>
    /// Observes events using a synchronous callback. Callbacks run in registration order.
    /// </summary>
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

    /// <summary>Awaits each event callback in registration order.</summary>
    public static IMessageBusHostBuilder AddEventHandler<TEvent>(
        this IMessageBusHostBuilder builder,
        Func<TEvent, Task> handler,
        string? name = null)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(handler);
        return builder.AddEventHandler<TEvent>((message, _) => handler(message), name);
    }

    /// <summary>
    /// Observes events using an asynchronous callback. Callbacks run in registration order.
    /// </summary>
    public static IMessageBusHostBuilder AddEventHandler<TEvent>(
        this IMessageBusHostBuilder builder,
        Func<TEvent, CancellationToken, Task> handler,
        string? name = null)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        builder.Services.AddSingleton(new Subscription<TEvent>(handler));
        builder.Services.TryAddScoped<EventObserver<TEvent>>();
        return AddPeer<TEvent, EventObserver<TEvent>>(
            builder, ConsumerFactory.Subscribe<EventObserver<TEvent>, TEvent>, name);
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
            builder, ConsumerFactory.Request<Responder<TRequest, TResponse>, TRequest, TResponse>, name);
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
            builder, ConsumerFactory.Send<Responder<TRequest>, TRequest>, name);
    }

    private static IMessageBusHostBuilder AddPeer<TMessage, THandler>(
        IMessageBusHostBuilder builder,
        Func<Consumer> factory,
        string? name)
    {
        if (!builder.Services.Any(s => s.ServiceType == typeof(PeerConvention)))
        {
            var convention = new PeerConvention();
            builder.Services.AddSingleton(convention);
            builder.AddConvention(convention);
        }

        return builder.AddConsumer(factory, descriptor =>
        {
            var context = descriptor.Extend().Context;
            var identity = context.Naming.GetMessageIdentity(typeof(TMessage));
            var key = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(identity)), 0, 6);
            var role = typeof(THandler).Name.Split('`')[0];
            descriptor.Name(name ?? $"Test{typeof(TMessage).Name.Split('`')[0]}{role}{key}");
        });
    }

    private interface ITestPeer;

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

    private sealed record Subscription<TEvent>(Func<TEvent, CancellationToken, Task> Handler);

    private sealed class EventObserver<TEvent>(IEnumerable<Subscription<TEvent>> subscriptions)
        : IEventHandler<TEvent>, ITestPeer
    {
        public async ValueTask HandleAsync(TEvent message, CancellationToken cancellationToken)
        {
            foreach (var subscription in subscriptions)
            {
                await subscription.Handler(message, cancellationToken).ConfigureAwait(false);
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
