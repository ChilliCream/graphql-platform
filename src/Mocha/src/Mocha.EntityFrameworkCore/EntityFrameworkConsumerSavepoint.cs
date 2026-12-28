using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Mocha.EntityFrameworkCore;

internal sealed class EntityFrameworkConsumerSavepoint(
    IFeatureCollection features,
    DbContext dbContext,
    IDbContextTransaction transaction,
    IConsumerSavepoint? outer) : IConsumerSavepoint, IDisposable
{
    private const string Name = "__MochaRequest";
    private static readonly IDisposable s_emptyScope = new EmptyScope();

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

    void IDisposable.Dispose() => features.Set(outer);

    /// <summary>
    /// Makes a savepoint available to the consumer until the returned scope is disposed, without creating or rolling
    /// back the database savepoint.
    /// </summary>
    internal static IDisposable Push(
        IConsumeContext context,
        DbContext dbContext,
        IDbContextTransaction transaction,
        bool canCheckResponse)
    {
        if (!canCheckResponse)
        {
            return s_emptyScope;
        }

        var features = context.Features;
        var outer = features.Get<IConsumerSavepoint>();
        var savepoint = new EntityFrameworkConsumerSavepoint(features, dbContext, transaction, outer);
        features.Set<IConsumerSavepoint>(savepoint);
        return savepoint;
    }

    private sealed class EmptyScope : IDisposable
    {
        public void Dispose() { }
    }
}
