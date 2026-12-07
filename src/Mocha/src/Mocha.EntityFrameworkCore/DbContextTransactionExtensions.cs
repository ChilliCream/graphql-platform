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
        => context.GetSystemTransaction() is not null;

    /// <summary>
    /// Returns the <see cref="Transaction"/> that the connection of the context takes part in, either enlisted
    /// explicitly or joined as the ambient transaction, or <c>null</c> when it takes part in none.
    /// </summary>
    public static Transaction? GetSystemTransaction(this DbContext context)
        => context.GetService<IDbContextTransactionManager>() is ITransactionEnlistmentManager manager
            ? manager.EnlistedTransaction ?? manager.CurrentAmbientTransaction
            : Transaction.Current;
}
