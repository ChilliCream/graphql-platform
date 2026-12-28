using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    /// Wraps each consumer invocation in a database transaction, committing when it completes
    /// and rolling back when it throws.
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

internal sealed class EntityFrameworkTransactionConsumeMiddleware(Type contextType, bool canCheckResponse)
{
    private readonly OutboxSendAfterCommit _sendAfterCommit = new(contextType);

    public async ValueTask InvokeAsync(IConsumeContext context, ConsumerDelegate next)
    {
        var dbContext = (DbContext)context.Services.GetRequiredService(contextType);

        var transaction = await dbContext.Database
            .BeginTransactionAsync(context.CancellationToken)
            .ConfigureAwait(false);
        await using var transactionDisposal = transaction.ConfigureAwait(false);

        IConsumerSavepoint? outer = null;
        if (canCheckResponse)
        {
            outer = context.Features.Get<IConsumerSavepoint>();
            context.Features.Set<IConsumerSavepoint>(
                new EntityFrameworkConsumerSavepoint(dbContext, transaction, outer));
        }

        try
        {
            await _sendAfterCommit
                .CommitAsync(context, next, dbContext, transaction, CommitAsync)
                .ConfigureAwait(false);
        }
        finally
        {
            if (canCheckResponse)
            {
                context.Features.Set(outer);
            }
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

    public static ConsumerMiddlewareConfiguration Create(Type contextType)
        => new(
            (factoryContext, next) =>
            {
                var canCheckResponse = factoryContext.Consumer is IFailureCheckConsumer { CanCheckResponse: true };
                var middleware = new EntityFrameworkTransactionConsumeMiddleware(contextType, canCheckResponse);
                return ctx => middleware.InvokeAsync(ctx, next);
            },
            "EntityFrameworkTransaction");
}
