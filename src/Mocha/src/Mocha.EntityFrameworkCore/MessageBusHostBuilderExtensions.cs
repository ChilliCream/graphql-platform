using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Mocha.Outbox;
using Mocha.Scheduling;
using System.Runtime.ExceptionServices;

namespace Mocha.EntityFrameworkCore;

/// <summary>
/// Provides extension methods on <see cref="IMessageBusHostBuilder"/> for integrating Entity Framework Core
/// persistence with the message bus infrastructure.
/// </summary>
public static class MessageBusHostBuilderExtensions
{
    /// <summary>
    /// Registers an Entity Framework Core <see cref="DbContext"/> with the message bus host and
    /// configures persistence features such as outbox and saga storage.
    /// </summary>
    /// <typeparam name="TContext">The <see cref="DbContext"/> type used for messaging persistence.</typeparam>
    /// <param name="builder">The message bus host builder to configure.</param>
    /// <param name="configure">A delegate that configures Entity Framework Core features on the builder.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IMessageBusHostBuilder AddEntityFramework<TContext>(
        this IMessageBusHostBuilder builder,
        Action<IEntityFrameworkCoreBuilder> configure)
        where TContext : DbContext
    {
        var persistenceBuilder = new EntityFrameworkCoreBuilder
        {
            Services = builder.Services,
            HostBuilder = builder,
            ContextType = typeof(TContext),
            Name = typeof(TContext).FullName ?? typeof(TContext).Name
        };

        configure(persistenceBuilder);

        builder.Services.AddOptions<MessagingDbContextOptions>(persistenceBuilder.Name);

        builder.Services.TryAddKeyedSingleton(
            typeof(TContext),
            static (services, contextType) => new MessagingDbContextServices(
                services.GetKeyedService<IOutboxSignal>(contextType),
                services.GetService<ISchedulerSignal>(),
                services.GetTimeProvider()));

        builder.Services.TryAddEnumerable(ServiceDescriptor.Singleton<
            IDbContextOptionsConfiguration<TContext>,
            MessagingDbContextOptionsConfiguration<TContext>
        >(static services => new MessagingDbContextOptionsConfiguration<TContext>(
            services.GetRequiredService<IOptionsMonitor<MessagingDbContextOptions>>(),
            services.GetRequiredKeyedService<MessagingDbContextServices>(typeof(TContext)))));

        return builder;
    }
}

/// <summary>
/// Provides extension methods on <see cref="IEntityFrameworkCoreBuilder"/> for configuring
/// resilience and transaction middleware for Entity Framework Core consumers.
/// </summary>
public static class EntityFrameworkCoreBuilderExtensions
{
    /// <summary>
    /// Wraps consumer execution with the DbContext execution strategy, enabling automatic retry
    /// for transient database failures such as connection drops or deadlocks.
    /// </summary>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UseResilience(this IEntityFrameworkCoreBuilder builder)
    {
        builder.HostBuilder.ConfigureMessageBus(x =>
            x.ConfigureFeature(f =>
                f.Set(new ConsumerExecutionStrategyFeature
                {
                    Strategy = new EntityFrameworkConsumerExecutionStrategy(builder.ContextType)
                })));

        return builder;
    }

    /// <summary>
    /// Wraps each consumer invocation in a database transaction, committing on success
    /// and rolling back on failure.
    /// </summary>
    /// <param name="builder">The Entity Framework Core builder to configure.</param>
    /// <returns>The same <paramref name="builder"/> instance for chaining.</returns>
    public static IEntityFrameworkCoreBuilder UseTransaction(this IEntityFrameworkCoreBuilder builder)
    {
        builder.HostBuilder.ConfigureMessageBus(x =>
            x.UseConsume(EntityFrameworkTransactionConsumeMiddleware.Create(builder.ContextType))
        );
        return builder;
    }
}

internal sealed class EntityFrameworkConsumerExecutionStrategy(Type contextType) : IConsumerExecutionStrategy
{
    public async ValueTask ExecuteAsync(IConsumeContext context, Func<CancellationToken, ValueTask> executeAttempt)
    {
        var scope = context.Services.CreateAsyncScope();

        try
        {
            var dbContext = (DbContext)scope.ServiceProvider.GetRequiredService(contextType);
            var strategy = dbContext.Database.CreateExecutionStrategy();

            if (!strategy.RetriesOnFailure)
            {
                await executeAttempt(context.CancellationToken).ConfigureAwait(false);
                return;
            }

            try
            {
                await strategy
                    .ExecuteAsync(
                        executeAttemptToken => executeAttempt(executeAttemptToken).AsTask(),
                        context.CancellationToken)
                    .ConfigureAwait(false);
            }
            catch (RetryLimitExceededException exception)
                when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }
        finally
        {
            await scope.DisposeAsync().ConfigureAwait(false);
        }
    }
}

internal sealed class EntityFrameworkTransactionConsumeMiddleware(Type contextType)
{
    private static readonly TimeSpan s_sendAfterCommitTimeout = TimeSpan.FromSeconds(30);

    public async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        var dbContext = (DbContext)context.Services.GetRequiredService(contextType);
        var dispatcher = context.Services.GetKeyedService<IOutboxTransactionDispatcher>(contextType);
        var state = dispatcher is null ? null : dbContext.GetInfrastructure().GetService<DbContextOutboxState>();

        var transaction = await dbContext.Database
            .BeginTransactionAsync(context.CancellationToken)
            .ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);

        if (dispatcher is null || state is null)
        {
            await CommitAsync(context, next, transaction);
            return;
        }

        var transactionId = transaction.TransactionId;

        state.SuppressCommitSignal = true;

        try
        {
            await CommitAsync(context, next, transaction);
        }
        catch (Exception)
        {
            // A commit that took effect before it failed still has messages for the processor.
            SignalUnsignaledCommit(state, dbContext);
            throw;
        }
        finally
        {
            state.SuppressCommitSignal = false;
        }

        if (state.HasUnsignaledCommit)
        {
            state.HasUnsignaledCommit = false;

            await DispatchAfterCommitAsync(context, dispatcher, dbContext, transactionId);
        }
    }

    private static async ValueTask CommitAsync(
        IConsumeContext context,
        ConsumerDelegate next,
        IDbContextTransaction transaction)
    {
        try
        {
            await next(context).ConfigureAwait(false);

            await transaction.CommitAsync(context.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            await transaction.RollbackAsync(context.CancellationToken).ConfigureAwait(false);
            throw;
        }
    }

    private static void SignalUnsignaledCommit(DbContextOutboxState state, DbContext dbContext)
    {
        if (state.HasUnsignaledCommit)
        {
            state.HasUnsignaledCommit = false;
            dbContext.GetMessagingServices().OutboxSignal?.Set();
        }
    }

    private static async ValueTask DispatchAfterCommitAsync(
        IConsumeContext context,
        IOutboxTransactionDispatcher dispatcher,
        DbContext dbContext,
        Guid transactionId)
    {
        var sent = false;

        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            timeout.CancelAfter(s_sendAfterCommitTimeout);

            sent = await dispatcher.DispatchAsync(dbContext, transactionId, timeout.Token);
        }
        catch (Exception exception)
        {
            context.Services
                .GetService<ILogger<EntityFrameworkTransactionConsumeMiddleware>>()
                ?.OutboxSendAfterCommitFailed(exception);
        }

        if (!sent)
        {
            dbContext.GetMessagingServices().OutboxSignal?.Set();
        }
    }

    public static ConsumerMiddlewareConfiguration Create(Type contextType)
        => new(
            (_, next) =>
            {
                var middleware = new EntityFrameworkTransactionConsumeMiddleware(contextType);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "EntityFrameworkTransaction");
}
