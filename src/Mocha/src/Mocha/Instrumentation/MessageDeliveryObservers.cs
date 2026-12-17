using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;

namespace Mocha;

internal sealed partial class MessageDeliveryObservers(
    IMessageDeliveryObserver[] observers,
    ILogger<MessageDeliveryObservers> logger)
{
    public void Report(in MessageDeliveryEvent delivery)
    {
        foreach (var observer in observers)
        {
            try
            {
                observer.OnDelivery(delivery);
            }
            catch (Exception ex)
            {
                LogObserverFailed(logger, ex, delivery.Kind);
            }
        }
    }

    public async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate consume)
    {
        Report(new(MessageDeliveryKind.HandlerStarted, context, context.Envelope));
        try
        {
            await consume(context).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            Report(new(MessageDeliveryKind.HandlerFailed, context, context.Envelope, ex));
            throw;
        }

        Report(new(MessageDeliveryKind.HandlerSucceeded, context, context.Envelope));
    }

    [LoggerMessage(LogLevel.Warning, "An observer failed while reporting {Kind}")]
    private static partial void LogObserverFailed(
        ILogger logger,
        Exception exception,
        MessageDeliveryKind kind);
}

/// <summary>
/// Reports provider-specific delivery decisions to diagnostic event listeners.
/// </summary>
public static class MessageDeliveryExtensions
{
    /// <summary>
    /// Reports a delivery event to registered <see cref="IMessageDeliveryObserver"/> listeners.
    /// Calls are synchronous and do nothing when no listener has opted in.
    /// </summary>
    public static void ReportDelivery(this IMessagingRuntime runtime, in MessageDeliveryEvent delivery)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        runtime.GetDeliveryObservers()?.Report(delivery);
    }

    internal static MessageDeliveryObservers? GetDeliveryObservers(this IMessagingRuntime runtime)
        => runtime is MessagingRuntime messaging
            ? messaging.DeliveryObservers
            : runtime?.Services?.GetService<MessageDeliveryObservers>();

    internal static void ReportDelivery(
        this IExecutionContext context,
        MessageDeliveryKind kind,
        Exception? error = null,
        string? token = null,
        TimeSpan? delay = null)
    {
        context.Runtime.GetDeliveryObservers()?.Report(
            new MessageDeliveryEvent(
                kind,
                context,
                context is IDispatchContext dispatch ? dispatch.Envelope : (context as IMessageContext)?.Envelope,
                error,
                token,
                Delay: delay));
    }
}
