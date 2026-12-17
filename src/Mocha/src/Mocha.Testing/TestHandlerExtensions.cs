using Microsoft.Extensions.DependencyInjection;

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
        Action<TEvent> handler)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(handler);
        return builder.AddEventHandler<TEvent>((message, _) =>
        {
            handler(message);
            return Task.CompletedTask;
        });
    }

    /// <summary>
    /// Observes events using an asynchronous callback. Callbacks run in registration order.
    /// </summary>
    public static IMessageBusHostBuilder AddEventHandler<TEvent>(
        this IMessageBusHostBuilder builder,
        Func<TEvent, CancellationToken, Task> handler)
        where TEvent : notnull
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        builder.Services.AddSingleton(new Subscription<TEvent>(handler));
        return builder.AddEventHandler<EventObserver<TEvent>>(
            d => d.Name($"Test{typeof(TEvent).Name}Observer"));
    }

    /// <summary>
    /// Responds to requests with a synchronous callback. The last registered callback wins.
    /// </summary>
    public static IMessageBusHostBuilder AddRequestHandler<TRequest, TResponse>(
        this IMessageBusHostBuilder builder,
        Func<TRequest, TResponse> handler)
        where TRequest : IEventRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(handler);
        return builder.AddRequestHandler<TRequest, TResponse>(
            (message, _) => Task.FromResult(handler(message)));
    }

    /// <summary>
    /// Responds to requests with an asynchronous callback. The last registered callback wins.
    /// </summary>
    public static IMessageBusHostBuilder AddRequestHandler<TRequest, TResponse>(
        this IMessageBusHostBuilder builder,
        Func<TRequest, CancellationToken, Task<TResponse>> handler)
        where TRequest : IEventRequest<TResponse>
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        builder.Services.AddSingleton(new Responder<TRequest, TResponse>(handler));
        return builder.AddConsumer(ConsumerFactory.Request<Responder<TRequest, TResponse>, TRequest, TResponse>);
    }

    /// <summary>
    /// Handles commands without a response payload. The last registered callback wins.
    /// </summary>
    public static IMessageBusHostBuilder AddRequestHandler<TRequest>(
        this IMessageBusHostBuilder builder,
        Func<TRequest, CancellationToken, Task> handler)
        where TRequest : notnull
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(handler);

        builder.Services.AddSingleton(new Responder<TRequest>(handler));
        return builder.AddConsumer(ConsumerFactory.Send<Responder<TRequest>, TRequest>);
    }

    private sealed record Subscription<TEvent>(Func<TEvent, CancellationToken, Task> Handler);

    private sealed class EventObserver<TEvent>(IEnumerable<Subscription<TEvent>> subscriptions)
        : IEventHandler<TEvent>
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
        : IEventRequestHandler<TRequest, TResponse>
        where TRequest : IEventRequest<TResponse>
    {
        public ValueTask<TResponse> HandleAsync(TRequest request, CancellationToken cancellationToken)
            => new(handler(request, cancellationToken));
    }

    private sealed class Responder<TRequest>(Func<TRequest, CancellationToken, Task> handler)
        : IEventRequestHandler<TRequest>
        where TRequest : notnull
    {
        public ValueTask HandleAsync(TRequest request, CancellationToken cancellationToken)
            => new(handler(request, cancellationToken));
    }
}
