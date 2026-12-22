using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres;
using Mocha.Features;

namespace Mocha.Inbox;

/// <summary>
/// Provides extension methods on <see cref="IEntityFrameworkCoreBuilder"/> for registering
/// the Postgres inbox infrastructure including the cleanup worker and message deduplication.
/// </summary>
public static class InboxServiceCollectionExtensions
{
    /// <summary>
    /// Registers the full Postgres inbox pipeline: table info discovery from the EF Core model,
    /// pre-built SQL queries, a hosted background cleanup worker, and a scoped
    /// <see cref="IMessageInbox"/> backed by direct Npgsql commands.
    /// </summary>
    /// <remarks>
    /// The first call of this method provides the inbox. The bus fails to start when
    /// <c>UseTransaction()</c> of its <see cref="DbContext"/> is called after it, or when that of
    /// another context is called before it, unless that of its own context is called even earlier.
    /// </remarks>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <param name="configure">An optional action to configure <see cref="InboxOptions"/>.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UsePostgresInbox(
        this IEntityFrameworkCoreBuilder builder,
        Action<InboxOptions>? configure = null)
    {
        var contextType = builder.ContextType;

        builder.HostBuilder.UseInboxCore();

        if (configure is not null)
        {
            builder.Services.Configure(configure);
        }
        else
        {
            builder.Services.Configure<InboxOptions>(static _ => { });
        }

        // Configure PostgresTableInfo for Inbox
        builder
            .Services.AddOptions<PostgresTableInfo>(builder.Name)
            .Configure<IServiceProvider>((options, sp) =>
            {
                using var scope = sp.CreateScope();
                var dbContext = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
                var model = dbContext.Model;

                ConfigureInboxTableInfo(options.Inbox, model);
            });

        // Configure PostgresMessageInboxOptions with pre-built queries
        builder
            .Services.AddOptions<PostgresMessageInboxOptions>(builder.Name)
            .Configure<IServiceProvider, IOptionsMonitor<PostgresTableInfo>>((options, sp, tableInfoMonitor) =>
            {
                using var scope = sp.CreateScope();
                var dbContext = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
                options.ConnectionString =
                    dbContext.Database.GetConnectionString() ??
                    throw new InvalidOperationException(
                        $"Could not read the connection string from '{contextType.Name}'");
                var tableInfo = tableInfoMonitor.Get(builder.Name);
                options.Queries = PostgresMessageInboxQueries.From(tableInfo.Inbox);
            });

        builder.Services.AddSingleton(sp =>
            new MessageBusInboxWorker(
                sp.GetRequiredService<IOptions<InboxOptions>>(),
                sp,
                sp.GetService<TimeProvider>() ?? TimeProvider.System,
                sp.GetRequiredService<ILogger<InboxCleanupProcessor>>(),
                sp.GetRequiredService<ILogger<MessageBusInboxWorker>>()));

        builder.Services.AddHostedService(sp => sp.GetRequiredService<MessageBusInboxWorker>());

        // Only the first registration provides the inbox, so only its context is checked.
        if (builder.Services.All(static s => s.ServiceType != typeof(IMessageInbox)))
        {
            builder.HostBuilder.ConfigureDescriptorContext(context => EnsureInboxOrder(
                context.Features.GetRequired<MiddlewareFeature>().HandlerMiddlewares,
                contextType));
        }

        builder.Services.TryAddScoped<IMessageInbox>(sp =>
            PostgresMessageInbox.Create(contextType, builder.Name, sp));

        return builder;
    }

    /// <summary>
    /// Throws when the order of the consume middlewares does not suit the inbox of the context.
    /// </summary>
    private static void EnsureInboxOrder(
        IReadOnlyList<ConsumerMiddlewareConfiguration> middlewares,
        Type contextType)
    {
        var isAfterInbox = false;
        Type? otherContextType = null;

        foreach (var configuration in middlewares)
        {
            if (configuration.Key == InboxConsumerMiddlewares.Inbox.Key)
            {
                isAfterInbox = true;
            }
            else if (configuration.Middleware.Target
                is EntityFrameworkTransactionConsumeMiddleware transaction)
            {
                if (transaction.ContextType == contextType)
                {
                    if (isAfterInbox)
                    {
                        throw ThrowHelper.InboxBeforeTransaction(contextType);
                    }

                    break;
                }

                if (!isAfterInbox)
                {
                    otherContextType ??= transaction.ContextType;
                }
            }
        }

        if (otherContextType is not null)
        {
            throw ThrowHelper.InboxAfterOtherTransaction(contextType, otherContextType);
        }
    }

    private static void ConfigureInboxTableInfo(InboxTableInfo inbox, IModel model)
    {
        var inboxEntity = model.FindEntityType(typeof(InboxMessage));
        if (inboxEntity is null)
        {
            return;
        }

        var tableName = inboxEntity.GetTableName();
        var schema = inboxEntity.GetSchema();

        if (tableName is not null)
        {
            inbox.Table = tableName;
        }

        if (schema is not null)
        {
            inbox.Schema = schema;
        }

        var storeObject = StoreObjectIdentifier.Create(inboxEntity, StoreObjectType.Table);
        if (storeObject is null)
        {
            return;
        }

        var messageIdProperty = inboxEntity.FindProperty(nameof(InboxMessage.MessageId));
        if (messageIdProperty is not null)
        {
            var columnName = messageIdProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                inbox.MessageId = columnName;
            }
        }

        var consumerTypeProperty = inboxEntity.FindProperty(nameof(InboxMessage.ConsumerType));
        if (consumerTypeProperty is not null)
        {
            var columnName = consumerTypeProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                inbox.ConsumerType = columnName;
            }
        }

        var messageTypeProperty = inboxEntity.FindProperty(nameof(InboxMessage.MessageType));
        if (messageTypeProperty is not null)
        {
            var columnName = messageTypeProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                inbox.MessageType = columnName;
            }
        }

        var processedAtProperty = inboxEntity.FindProperty(nameof(InboxMessage.ProcessedAt));
        if (processedAtProperty is not null)
        {
            var columnName = processedAtProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                inbox.ProcessedAt = columnName;
            }
        }
    }
}
