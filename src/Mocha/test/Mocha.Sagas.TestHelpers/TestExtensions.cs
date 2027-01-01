using Npgsql;

namespace Mocha.Sagas.Tests;

public static class TestExtensions
{
    /// <summary>
    /// Handles an event with the saga, then cancels the timeout of a saga that ended and dispatches the
    /// messages that the saga produced, as the saga consumer does after it commits the saga transaction.
    /// </summary>
    public static async Task<bool> HandleEventAndDispatchAsync(this Saga saga, IConsumeContext context)
    {
        var feature = context.GetSagaFeature();
        feature.PendingDispatches.Clear();

        var handled = await saga.HandleEvent(context).ConfigureAwait(false);

        var bus = context.GetBus();
        if (feature.TimeoutCancellation is { } cancel)
        {
            feature.TimeoutCancellation = null;
            await cancel(bus, context.CancellationToken).ConfigureAwait(false);
        }

        foreach (var dispatch in feature.PendingDispatches)
        {
            await dispatch(bus, context.CancellationToken).ConfigureAwait(false);
        }

        return handled;
    }

    // TODO: MessageBusMigrator doesn't exist in this codebase - needs to be adapted or removed
    public static async Task MigrateAsync(this NpgsqlConnection connection)
    {
        // Stubbed out - MessageBusMigrator not available
        await Task.CompletedTask.ConfigureAwait(false);
    }
}
