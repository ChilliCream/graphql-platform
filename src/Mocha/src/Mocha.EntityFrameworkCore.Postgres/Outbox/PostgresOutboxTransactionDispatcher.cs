using Microsoft.EntityFrameworkCore;
using Mocha.EntityFrameworkCore;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Sends the outbox messages of a committed transaction through the connection of the context that wrote them.
/// </summary>
internal sealed class PostgresOutboxTransactionDispatcher(PostgresOutboxProcessor processor)
    : IOutboxTransactionDispatcher
{
    public async ValueTask<bool> DispatchAsync(
        DbContext context,
        Guid transactionId,
        CancellationToken cancellationToken)
    {
        var connection = (NpgsqlConnection)context.Database.GetDbConnection();

        try
        {
            await context.Database.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);

            return await processor
                .DispatchTransactionAsync(connection, transactionId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            await context.Database.CloseConnectionAsync().ConfigureAwait(false);
        }
    }
}
