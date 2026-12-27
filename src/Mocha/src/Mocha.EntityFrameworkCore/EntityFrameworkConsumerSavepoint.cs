using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Mocha.EntityFrameworkCore;

internal sealed class EntityFrameworkConsumerSavepoint(
    DbContext dbContext,
    IDbContextTransaction transaction,
    IConsumerSavepoint? outer) : IConsumerSavepoint
{
    private const string Name = "__MochaRequest";

    public async ValueTask CreateAsync(CancellationToken cancellationToken)
    {
        if (!transaction.SupportsSavepoints)
        {
            throw ThrowHelper.SavepointsNotSupported(dbContext.GetType());
        }

        if (outer is not null)
        {
            await outer.CreateAsync(cancellationToken).ConfigureAwait(false);
        }

        await transaction.CreateSavepointAsync(Name, cancellationToken).ConfigureAwait(false);
    }

    public async ValueTask RollbackAsync(CancellationToken cancellationToken)
    {
        // A later save could otherwise write the handler's pending changes.
        dbContext.ChangeTracker.Clear();
        await transaction.RollbackToSavepointAsync(Name, cancellationToken).ConfigureAwait(false);

        if (outer is not null)
        {
            await outer.RollbackAsync(cancellationToken).ConfigureAwait(false);
        }
    }
}
