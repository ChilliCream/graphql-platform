using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Properties;

namespace Mocha.EntityFrameworkCore;

internal static class ThrowHelper
{
    public static InvalidOperationException DbContextNotRegistered(Type contextType)
        => new(
            $"The {nameof(DbContext)} '{contextType.FullName}' is not registered as a service. "
            + $"Register it with {nameof(EntityFrameworkServiceCollectionExtensions.AddDbContext)}, "
            + $"{nameof(EntityFrameworkServiceCollectionExtensions.AddDbContextPool)}, "
            + $"{nameof(EntityFrameworkServiceCollectionExtensions.AddDbContextFactory)} or "
            + $"{nameof(EntityFrameworkServiceCollectionExtensions.AddPooledDbContextFactory)}.");

    public static DbUpdateConcurrencyException SagaStateDeleted(string sagaName, Guid id)
        => new(
            string.Format(
                EntityFrameworkResources.DbContextSagaStore_StateDeleted,
                id,
                sagaName));

    public static DbUpdateConcurrencyException SagaStateExists(string sagaName, Guid id)
        => new(string.Format(
            EntityFrameworkResources.DbContextSagaStore_SaveAsync_StateExists,
            id,
            sagaName));

    public static DbUpdateConcurrencyException SagaStateInsertFailed(
        string sagaName,
        Guid id,
        Exception innerException)
        => new(
            string.Format(
                EntityFrameworkResources.DbContextSagaStore_SaveAsync_InsertFailed,
                id,
                sagaName),
            innerException);

    public static InvalidOperationException OutboxNotConfigured(Type type)
        => new($"The {nameof(DbContext)} '{type.FullName}' has no outbox. "
            + $"Register one with {nameof(MessageBusHostBuilderExtensions.AddEntityFramework)}<{type.Name}>"
            + "(x => x.UsePostgresOutbox()) "
            + "and create the context through dependency injection "
            + $"({nameof(EntityFrameworkServiceCollectionExtensions.AddDbContext)}, "
            + $"{nameof(EntityFrameworkServiceCollectionExtensions.AddDbContextFactory)}, "
            + $"{nameof(EntityFrameworkServiceCollectionExtensions.AddDbContextPool)} or "
            + $"{nameof(EntityFrameworkServiceCollectionExtensions.AddPooledDbContextFactory)}), "
            + "or construct it with options resolved from dependency injection; "
            + "options built by hand are not supported.");

    public static ObjectDisposedException OutboxContextDisposed()
        => new(
            nameof(DbContextOutbox),
            $"The {nameof(DbContext)} owning this outbox has been disposed or returned to its pool.");

    public static InvalidOperationException OutboxBusNotSupported(Type type)
        => new(
            $"The message bus '{type.Name}' wraps or replaces the message bus that Mocha registers, and a "
            + $"{nameof(DbContext)} outbox cannot stage messages through it. "
            + "Register behavior for outgoing messages as dispatch middleware instead.");
}
