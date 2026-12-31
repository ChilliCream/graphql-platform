using System.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Outbox;

/// <summary>
/// Deletes every message of the outbox table of one DbContext.
/// </summary>
internal sealed class PostgresOutboxPendingMessageStore(
    IServiceProvider services,
    PostgresMessageOutboxOptions options) : IPendingMessageStore
{
    // The relay hands a message for later to the scheduled message store, which comes after.
    public int Order => 0;

    public async ValueTask ClearAsync(CancellationToken cancellationToken)
    {
        var scope = services.CreateAsyncScope();
        await using var scopeDisposal = scope.ConfigureAwait(false);
        var connection = options.CreateConnection(scope.ServiceProvider);
        await using var connectionDisposal = connection.ConfigureAwait(false);

        // The messages stay deleted when a transaction scope of the caller is rolled back.
        using (new TransactionScope(
            TransactionScopeOption.Suppress,
            TransactionScopeAsyncFlowOption.Enabled))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        }

        var command = connection.CreateCommand();
        await using var commandDisposal = command.ConfigureAwait(false);
        command.CommandText = options.Queries.DeleteAllEvents;
        // Only the token ends the wait for a relay that is sending.
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
