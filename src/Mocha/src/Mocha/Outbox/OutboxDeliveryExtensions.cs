using Mocha.Middlewares;

namespace Mocha.Outbox;

internal interface ITransactionalMessageOutbox
{
    ValueTask PersistAsync(
        MessageEnvelope envelope,
        IDispatchContext context,
        MessageDeliveryObservers observers);
}

internal static class OutboxDeliveryExtensions
{
    public static ValueTask PersistAsync(
        this IMessageOutbox outbox,
        MessageEnvelope envelope,
        IDispatchContext context)
    {
        if (context.Runtime.GetDeliveryObservers() is not { } observers)
        {
            return outbox.PersistAsync(envelope, context.CancellationToken);
        }

        return outbox is ITransactionalMessageOutbox transactional
            ? transactional.PersistAsync(envelope, context, observers)
            : ObserveAsync(outbox, envelope, context, observers);
    }

    private static async ValueTask ObserveAsync(
        IMessageOutbox outbox,
        MessageEnvelope envelope,
        IDispatchContext context,
        MessageDeliveryObservers observers)
    {
        await outbox.PersistAsync(envelope, context.CancellationToken).ConfigureAwait(false);
        observers.Report(new(MessageDeliveryKind.OutboxStaged, context, envelope));
    }
}
