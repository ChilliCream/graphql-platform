using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;

namespace Mocha.EntityFrameworkCore;

internal static class DbContextTransactionExtensions
{
    /// <summary>
    /// Returns whether the connection of the context takes part in a <see cref="Transaction"/>, either enlisted
    /// explicitly or joined as the ambient transaction.
    /// </summary>
    public static bool HasSystemTransaction(this DbContext context)
        => context.GetService<IDbContextTransactionManager>() is ITransactionEnlistmentManager manager
            ? manager.EnlistedTransaction is not null || manager.CurrentAmbientTransaction is not null
            : Transaction.Current is not null;
}
