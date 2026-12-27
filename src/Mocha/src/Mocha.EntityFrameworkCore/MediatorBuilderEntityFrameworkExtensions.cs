using Microsoft.EntityFrameworkCore;
using Mocha.Mediator;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Extension methods for configuring Entity Framework Core transaction behavior
/// on the mediator pipeline.
/// </summary>
public static class MediatorBuilderEntityFrameworkExtensions
{
    /// <summary>
    /// Wraps only commands in a transaction using <typeparamref name="TContext"/> unless
    /// <see cref="MediatorEntityFrameworkOptions.ShouldCreateTransaction"/> decides otherwise; handlers save their own
    /// changes. The transaction rolls back on an exception or when a failure check rejects the final response.
    /// </summary>
    public static IMediatorHostBuilder UseEntityFrameworkTransactions<TContext>(
        this IMediatorHostBuilder builder,
        Action<MediatorEntityFrameworkOptions>? configure = null)
        where TContext : DbContext
    {
        builder.ConfigureMediator(b => b.UseEntityFrameworkTransactions<TContext>(configure));
        return builder;
    }

    /// <summary>
    /// Wraps only commands in a transaction using <typeparamref name="TContext"/> unless
    /// <see cref="MediatorEntityFrameworkOptions.ShouldCreateTransaction"/> decides otherwise; handlers save their own
    /// changes. The transaction rolls back on an exception or when a failure check rejects the final response.
    /// </summary>
    public static IMediatorBuilder UseEntityFrameworkTransactions<TContext>(
        this IMediatorBuilder builder,
        Action<MediatorEntityFrameworkOptions>? configure = null)
        where TContext : DbContext
    {
        var options = new MediatorEntityFrameworkOptions { ContextType = typeof(TContext) };
        configure?.Invoke(options);

        var feature = new EntityFrameworkTransactionFeature
        {
            ContextType = options.ContextType,
            ShouldCreateTransaction = options.ShouldCreateTransaction
        };

        builder.ConfigureFeature(features => features.Set(feature));
        builder.Use(EntityFrameworkTransactionMiddleware.Create());

        return builder;
    }
}
