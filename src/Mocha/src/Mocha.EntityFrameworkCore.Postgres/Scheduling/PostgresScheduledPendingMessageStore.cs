using System.Transactions;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Scheduling;

/// <summary>
/// Deletes every message of the scheduled message table of one DbContext.
/// </summary>
internal sealed class PostgresScheduledPendingMessageStore(
    IServiceProvider services,
    PostgresScheduledMessageOptions options) : IPendingMessageStore
{
    // The outbox comes first, because its relay hands messages to this store.
    public int Order => 100;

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
        command.CommandText = options.Queries.DeleteAllMessages;
        // Only the token ends the wait for a dispatcher that is sending.
        command.CommandTimeout = 0;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
