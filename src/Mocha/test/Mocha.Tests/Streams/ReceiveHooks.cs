using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;

namespace Mocha.Tests.Streams;

/// <summary>
/// A custom receive middleware of a test.
/// </summary>
internal static class ReceiveHooks
{
    /// <summary>
    /// Runs a hook before or after the rest of the receive pipeline of every record.
    /// </summary>
    public static Action<IMessageBusHostBuilder> Register(
        Func<IReceiveContext, ValueTask>? before = null,
        Func<IReceiveContext, ValueTask>? after = null)
        => Use(
            static (_, state, next) => async context =>
            {
                if (state.before is not null)
                {
                    await state.before(context);
                }

                await next(context);

                if (state.after is not null)
                {
                    await state.after(context);
                }
            },
            (before, after),
            before: ReceiveMiddlewares.MessageTypeSelection.Key);

    /// <summary>
    /// Runs the receive pipeline of every record as part of an activity.
    /// </summary>
    public static Action<IMessageBusHostBuilder> TraceAs(Activity parent)
        => Use(
            static (_, parent, next) => async context =>
            {
                Activity.Current = parent;
                await next(context);
            },
            parent,
            before: ReceiveMiddlewares.Instrumentation.Key);

    /// <summary>
    /// Wraps the end of the receive pipeline of every record, after its handlers are selected.
    /// </summary>
    public static Action<IMessageBusHostBuilder> Around(
        Func<IReceiveContext, ReceiveDelegate, ValueTask> hook)
        => Use(
            static (_, hook, next) => context => hook(context, next),
            hook,
            after: ReceiveMiddlewares.Routing.Key);

    /// <summary>
    /// Lets only a number of records past at a time.
    /// </summary>
    public static Action<IMessageBusHostBuilder> LimitConcurrency(int permits)
    {
        var limit = new SemaphoreSlim(permits);

        return Around(
            async (context, next) =>
            {
                await limit.WaitAsync();

                try
                {
                    await next(context);
                }
                finally
                {
                    limit.Release();
                }
            });
    }

    /// <summary>
    /// Calls the rest of the pipeline a second time when it fails, for one record or for all.
    /// </summary>
    public static Action<IMessageBusHostBuilder> RetryOnce(string? messageId = null)
        => Around(
            async (context, next) =>
            {
                try
                {
                    await next(context);
                }
                catch (Exception) when (!context.CancellationToken.IsCancellationRequested
                    && (messageId is null || context.MessageId == messageId))
                {
                    await next(context);
                }
            });

    /// <summary>
    /// Sets the message type of one record before the type is selected from the envelope.
    /// </summary>
    public static Action<IMessageBusHostBuilder> ChangeType(string messageId, Type type)
        => Use(
            static (services, state, next) =>
            {
                var messageTypes = services.GetRequiredService<IMessageTypeRegistry>();

                return context =>
                {
                    if (context.MessageId == state.messageId)
                    {
                        context.MessageType = messageTypes.GetMessageType(state.type);
                    }

                    return next(context);
                };
            },
            (messageId, type),
            before: ReceiveMiddlewares.MessageTypeSelection.Key);

    private static Action<IMessageBusHostBuilder> Use<TState>(
        Func<IServiceProvider, TState, ReceiveDelegate, ReceiveDelegate> create,
        TState state,
        string? before = null,
        string? after = null)
        => builder => builder.ConfigureMessageBus(
            b => b.UseReceive(
                new ReceiveMiddlewareConfiguration(
                    (factory, next) => create(factory.Services, state, next),
                    "TestHook"),
                before,
                after));
}
