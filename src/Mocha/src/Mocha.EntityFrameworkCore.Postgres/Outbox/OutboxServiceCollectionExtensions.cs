using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore;
using Mocha.EntityFrameworkCore.Postgres;
using Npgsql;

namespace Mocha.Outbox;

/// <summary>
/// Provides extension methods on <see cref="IEntityFrameworkCoreBuilder"/> for registering
/// the Postgres outbox infrastructure including the outbox processor, worker, and message persistence.
/// </summary>
public static class OutboxServiceCollectionExtensions
{
    /// <summary>
    /// Registers the full Postgres outbox pipeline: table info discovery from the EF Core model,
    /// the <see cref="PostgresOutboxProcessor"/>, a hosted background worker, and a scoped
    /// <see cref="IMessageOutbox"/> backed by direct Npgsql inserts.
    /// </summary>
    /// <remarks>
    /// This method also calls <see cref="OutboxEntityFrameworkCorePersistenceBuilderExtensions.UseOutboxCore"/>
    /// to register the EF Core interceptor that signals the processor when a transaction that wrote an outbox
    /// message commits.
    /// </remarks>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UsePostgresOutbox(this IEntityFrameworkCoreBuilder builder)
        => builder.UsePostgresOutbox(static _ => { });

    /// <summary>
    /// Registers the full Postgres outbox pipeline with the specified <see cref="PostgresOutboxOptions"/>.
    /// </summary>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <param name="configure">A delegate that configures the <see cref="PostgresOutboxOptions"/>.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UsePostgresOutbox(
        this IEntityFrameworkCoreBuilder builder,
        Action<PostgresOutboxOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        builder.UseOutboxCore();
        builder.Services.AddOptions<PostgresOutboxOptions>(builder.Name).Configure(configure);

        var contextType = builder.ContextType;

        if (builder.Services.Any(descriptor =>
            descriptor.ServiceType == typeof(PostgresOutboxProcessor)
            && Equals(descriptor.ServiceKey, contextType)))
        {
            return builder;
        }

        builder.Services.AddSingleton<IValidateOptions<PostgresOutboxOptions>>(
            new PostgresOutboxOptionsValidator(builder.Name));

        builder
            .Services.AddOptions<PostgresTableInfo>(builder.Name)
            .Configure<IServiceProvider>((options, sp) =>
            {
                using var scope = sp.CreateScope();
                var dbContext = scope.ServiceProvider.GetRequiredDbContext(contextType);
                var model = dbContext.Model;

                ConfigureOutboxTableInfo(options.Outbox, model);
            });

        builder
            .Services.AddOptions<PostgresMessageOutboxOptions>(builder.Name)
            .Configure<IOptionsMonitor<PostgresTableInfo>>((options, tableInfoMonitor) =>
            {
                options.CreateConnection = services =>
                {
                    var dbContext = services.GetRequiredDbContext(contextType);
                    return (NpgsqlConnection)((ICloneable)dbContext.Database.GetDbConnection()).Clone();
                };

                var tableInfo = tableInfoMonitor.Get(builder.Name);
                options.Queries = PostgresMessageOutboxQueries.From(tableInfo.Outbox);
            })
            .Configure<IOptionsMonitor<PostgresOutboxOptions>>((options, outboxOptions) =>
            {
                var outbox = outboxOptions.Get(builder.Name);
                options.PollingTimeProvider = outbox.PollingTimeProvider;
                options.PollingInterval = outbox.PollingInterval;
                options.MaxConcurrency = outbox.MaxConcurrency;
            });

        builder.Services.AddKeyedSingleton(contextType, (sp, _) =>
        {
            var optionsMonitor = sp.GetRequiredService<IOptionsMonitor<PostgresMessageOutboxOptions>>();
            var options = optionsMonitor.Get(builder.Name);
            return new PostgresOutboxProcessor(
                sp.GetRequiredService<ILogger<PostgresOutboxProcessor>>(),
                sp,
                sp.GetRequiredService<IMessagingRuntime>(),
                sp.GetRequiredService<IMessagingPools>(),
                sp.GetRequiredKeyedService<IOutboxSignal>(contextType),
                options);
        });

        builder.Services.AddKeyedSingleton<IOutboxTransactionDispatcher>(contextType, (sp, _) =>
            new PostgresOutboxTransactionDispatcher(sp.GetRequiredKeyedService<PostgresOutboxProcessor>(contextType)));

        builder.Services.AddKeyedSingleton(contextType, static (sp, key) =>
            new PostgresMessageBusOutboxWorker(sp.GetRequiredKeyedService<PostgresOutboxProcessor>(key)));
        builder.Services.AddMessagingHostedService<PostgresMessageBusOutboxWorker>(
            MessagingWorkers.Outbox,
            contextType);

        builder.Services.AddSingleton<IPendingMessageStore>(sp =>
        {
            var optionsMonitor = sp
                .GetRequiredService<IOptionsMonitor<PostgresMessageOutboxOptions>>();
            return new PostgresOutboxPendingMessageStore(sp, optionsMonitor.Get(builder.Name));
        });

        builder.Services.TryAddScoped<IMessageOutbox>(sp =>
            PostgresMessageOutbox.Create(contextType, builder.Name, sp)
        );

        builder.ConfigureEntityFrameworkServices(static services =>
        {
            services.AddScoped(static sp => new PostgresDbContextOutbox(sp.GetRequiredService<ICurrentDbContext>()));
            services.AddScoped<IDbContextOutboxSink>(static sp => sp.GetRequiredService<PostgresDbContextOutbox>());
            services.AddScoped<IResettableService>(static sp => sp.GetRequiredService<PostgresDbContextOutbox>());
            services.AddSingleton<IInterceptor, OutboxAtomicSaveInterceptor>();
            services.AddSingleton<IInterceptor, OutboxCommitProbeInterceptor>();
        });

        return builder;
    }

    internal static void ConfigureOutboxTableInfo(OutboxTableInfo outbox, IModel model)
    {
        var outboxEntity = model.FindEntityType(typeof(OutboxMessage));
        if (outboxEntity is null)
        {
            return;
        }

        var tableName = outboxEntity.GetTableName();
        var schema = outboxEntity.GetSchema();

        if (tableName is not null)
        {
            outbox.Table = tableName;
        }

        if (schema is not null)
        {
            outbox.Schema = schema;
        }

        var storeObject = StoreObjectIdentifier.Create(outboxEntity, StoreObjectType.Table);
        if (storeObject is null)
        {
            return;
        }

        var idProperty = outboxEntity.FindProperty(nameof(OutboxMessage.Id));
        if (idProperty is not null)
        {
            var columnName = idProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.Id = columnName;
            }
        }

        var envelopeProperty = outboxEntity.FindProperty(nameof(OutboxMessage.Envelope));
        if (envelopeProperty is not null)
        {
            var columnName = envelopeProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.Envelope = columnName;
            }
        }

        var timesSentProperty = outboxEntity.FindProperty(nameof(OutboxMessage.TimesSent));
        if (timesSentProperty is not null)
        {
            var columnName = timesSentProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.TimesSent = columnName;
            }
        }

        var createdAtProperty = outboxEntity.FindProperty(nameof(OutboxMessage.CreatedAt));
        if (createdAtProperty is not null)
        {
            var columnName = createdAtProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.CreatedAt = columnName;
            }
        }

        var transactionIdProperty = outboxEntity.FindProperty(nameof(OutboxMessage.TransactionId));
        if (transactionIdProperty is not null)
        {
            var columnName = transactionIdProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.TransactionId = columnName;
            }
        }

        var orderingKeyProperty = outboxEntity.FindProperty(nameof(OutboxMessage.OrderingKey));
        if (orderingKeyProperty is not null)
        {
            var columnName = orderingKeyProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.OrderingKey = columnName;
            }
        }

        var sequenceNumberProperty = outboxEntity.FindProperty(nameof(OutboxMessage.SequenceNumber));
        if (sequenceNumberProperty is not null)
        {
            var columnName = sequenceNumberProperty.GetColumnName(storeObject.Value);
            if (columnName is not null)
            {
                outbox.SequenceNumber = columnName;
            }
        }
    }
}

file sealed class PostgresOutboxOptionsValidator(string? name) : IValidateOptions<PostgresOutboxOptions>
{
    public ValidateOptionsResult Validate(string? optionsName, PostgresOutboxOptions options)
    {
        if (name is not null && name != optionsName)
        {
            return ValidateOptionsResult.Skip;
        }

        if (options.PollingInterval <= TimeSpan.Zero)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(PostgresOutboxOptions)}.{nameof(PostgresOutboxOptions.PollingInterval)} "
                + "must be greater than zero.");
        }

        if (options.MaxConcurrency <= 0)
        {
            return ValidateOptionsResult.Fail(
                $"{nameof(PostgresOutboxOptions)}.{nameof(PostgresOutboxOptions.MaxConcurrency)} "
                + "must be greater than zero.");
        }

        return ValidateOptionsResult.Success;
    }
}
