using System.Collections.Concurrent;
using System.Data.Common;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Inbox;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

/// <summary>
/// Tests that the inbox never leaves a mark behind for a message whose processing failed, so that the
/// next attempt runs the handler again.
/// </summary>
public sealed class PostgresInboxClaimTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Inbox_Should_RunHandlerAgain_When_FailedWithoutTransaction()
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder => builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox()));

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(2, probe.Attempts.Count);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_ClaimInTheTransactionOfEveryAttempt_When_SameContext(
        bool resilience)
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder => builder.AddEntityFramework<TestDbContext>(ef =>
            {
                if (resilience)
                {
                    ef.UseResilience();
                }

                ef.UseTransaction();
                ef.UsePostgresInbox();
            }),
            retryOnFailure: resilience);

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        // the claim is visible to the handler's transaction, and not to other connections
        Assert.Equal([new Attempt(1, 0), new Attempt(1, 0)], probe.Attempts);
        Assert.Equal(2, probe.TransactionIds.Distinct().Count());
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_RunHandlerAgain_When_FailedInTransactionOfOtherContext()
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder => Register(builder, PipelineOrder.InboxThenOtherTransaction));

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(2, probe.Attempts.Count);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(PipelineOrder.InboxThenOtherTransaction)]
    [InlineData(PipelineOrder.TransactionThenOtherTransactionThenInbox)]
    [InlineData(PipelineOrder.SecondContextInboxBeforeItsTransaction)]
    public async Task Inbox_Should_RunHandlerAgain_When_CommitOfOtherContextFails(
        PipelineOrder order)
    {
        // arrange
        var probe = new Probe { CommitFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder => Register(builder, order));

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(2, probe.Attempts.Count);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task Inbox_Should_RunBatchHandlerAgain_When_FirstAttemptFailed(
        bool useTransaction,
        int claimsSeenByHandler)
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder => builder.AddEntityFramework<TestDbContext>(ef =>
            {
                if (useTransaction)
                {
                    ef.UseTransaction();
                }

                ef.UsePostgresInbox();
            }),
            batch: true);

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(
            [new Attempt(claimsSeenByHandler, 0), new Attempt(claimsSeenByHandler, 0)],
            probe.Attempts);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_PassOnlyNewMessagesToEveryAttempt_When_BatchPartlyKnown(
        bool useTransaction)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartBatchHostAsync(probe, useTransaction);
        var known = Guid.NewGuid();
        var added = Guid.NewGuid();
        await PublishBatchAndWaitAsync(host, probe, known, Guid.NewGuid());
        probe.HandlerFailures = 1;

        // act
        await PublishBatchAndWaitAsync(host, probe, known, added);

        // assert
        Assert.Equal([[added], [added]], probe.HandledOrders.Skip(1));
        Assert.Equal(3, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_PassMessageOnceToEveryAttempt_When_SameMessageTwiceInBatch(
        bool useTransaction)
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartBatchHostAsync(probe, useTransaction);
        var twice = Guid.NewGuid();

        // act
        await PublishBatchAndWaitAsync(host, probe, twice, twice);

        // assert
        Assert.Equal([[twice], [twice]], probe.HandledOrders);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_SkipBatchHandler_When_EveryMessageOfBatchKnown(
        bool useTransaction)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartBatchHostAsync(probe, useTransaction);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await PublishBatchAndWaitAsync(host, probe, first, second);

        // act
        await PublishBatchAndWaitAsync(host, probe, first, second);

        // assert
        Assert.Single(probe.HandledOrders);
        Assert.Equal(2, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Inbox_Should_ClaimTheIdOfTheContext_When_SetByReceiveMiddleware(
        bool batch,
        bool useTransaction)
    {
        // arrange
        var probe = new Probe();
        var assignedIds = new ConcurrentQueue<string>();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                AddInbox(builder, useTransaction);
                // the producer sends no ID, so the envelope has none
                builder.ConfigureMessageBus(h => h.UseDispatch(
                    CreateMissingMessageId(),
                    before: "Serialization"));
                builder.ConfigureMessageBus(h => h.UseReceive(
                    CreateAssignedMessageId(assignedIds)));
            },
            batch: batch,
            batchSize: 2);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        // act
        if (batch)
        {
            await PublishBatchAndWaitAsync(host, probe, first, second);
        }
        else
        {
            await PublishAndWaitAsync(host, probe, new StockReserved(first));
            await PublishAndWaitAsync(host, probe, new StockReserved(second));
        }

        // assert
        Assert.Equal(
            new[] { first, second }.Order(),
            probe.HandledOrders.SelectMany(static o => o).Order());
        Assert.Equal(assignedIds.Order(), await GetClaimedIdsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_PassFullBatchToNextAttempt_When_ClaimFailsInTransaction()
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartBatchHostAsync(probe, useTransaction: true);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        await FailFirstInsertAsync(host);

        // act
        await PublishBatchAndWaitAsync(host, probe, first, second);

        // assert
        Assert.Equal(2, probe.HandledOrders.Count);
        Assert.Equal(new[] { first, second }.Order(), probe.HandledOrders.Last().Order());
        Assert.Equal(2, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_SkipHandler_When_CompletedWithoutTransaction(bool batch)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                builder.ConfigureMessageBus(h => h.UseDispatch(
                    CreateFixedMessageId(),
                    before: "Serialization"));
            },
            batch: batch);
        await PublishAndWaitAsync(host, probe);

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Single(probe.Attempts);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_SkipRedelivery_When_TokenCancelledAfterHandlerSucceeded(bool batch)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                builder.ConfigureMessageBus(h => h.UseConsume(
                    probe.CreateCancellableDelivery(),
                    before: "Retry"));
                builder.ConfigureMessageBus(h => h.UseDispatch(
                    CreateFixedMessageId(),
                    before: "Serialization"));
            },
            batch: batch);
        await PublishAndWaitAsync(host, probe);

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Single(probe.Attempts);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_RunHandlerAgain_When_MiddlewareAfterTheInboxFails()
    {
        // arrange
        var probe = new Probe { SaveFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                builder.ConfigureMessageBus(h => h.UseConsume(probe.CreateFailingSave()));
            });

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(2, probe.Attempts.Count);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Inbox_Should_RunHandlerAgain_When_FailedInTransactionScope(
        bool openConnectionFirst,
        bool enlist)
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                // a connection that is already open, or has Enlist=false, would not join the claim
                builder.ConfigureMessageBus(h => h.UseConsume(
                    CreateTransactionScope(openConnectionFirst),
                    before: InboxConsumerMiddlewares.Inbox.Key));
            },
            enlist: enlist);

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(2, probe.Attempts.Count);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(SerializableTransaction.Scope)]
    [InlineData(SerializableTransaction.ScopeJoinedBeforeInbox)]
    [InlineData(SerializableTransaction.Enlisted)]
    [InlineData(SerializableTransaction.Raw)]
    public async Task Inbox_Should_ClaimBeforeHandler_When_InTransactionAroundTheInbox(
        SerializableTransaction transaction)
    {
        // arrange
        var probe = new Probe { HandlerFailures = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder => AddInboxInSerializableTransaction(builder, transaction));

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal([new Attempt(1, 0), new Attempt(1, 0)], probe.Attempts);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(SerializableTransaction.Scope)]
    [InlineData(SerializableTransaction.ScopeJoinedBeforeInbox)]
    [InlineData(SerializableTransaction.Enlisted)]
    [InlineData(SerializableTransaction.Raw)]
    public async Task Inbox_Should_PersistEveryMessageOnce_When_MessagesOverlapInSerializableTransaction(
        SerializableTransaction transaction)
    {
        // arrange
        const int messages = 20;
        // the first two handlers wait for each other, so their transactions overlap
        var probe = new Probe { OverlappingShipments = 2 };
        await using var host = await StartHostAsync(
            probe,
            builder => AddInboxInSerializableTransaction(builder, transaction));

        // act
        using (var scope = host.Services.CreateScope())
        {
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

            for (var i = 0; i < messages; i++)
            {
                await bus.PublishAsync(
                    new OrderShipped(Guid.NewGuid()),
                    TestContext.Current.CancellationToken);
            }
        }

        for (var i = 0; i < messages; i++)
        {
            await WaitForCompletionAsync(probe);
        }

        // assert
        Assert.Equal(messages, await CountShippedOrdersAsync(host));
        Assert.Equal(messages, probe.Shipments);
        Assert.Equal(messages, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(InsertSetup.NoTransaction, 1, 0)]
    [InlineData(InsertSetup.RawTransaction, 2, 1)]
    [InlineData(InsertSetup.ScopeOnOpenConnection, 2, 1)]
    [InlineData(InsertSetup.ScopeWithoutEnlistment, 1, 0)]
    public async Task Inbox_Should_KeepHandlerChanges_When_InboxInsertFails(
        InsertSetup setup,
        int expectedShipments,
        int expectedClaims)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());

                if (setup != InsertSetup.NoTransaction)
                {
                    builder.ConfigureMessageBus(h => h.UseConsume(
                        setup == InsertSetup.RawTransaction
                            ? CreateRawTransaction(System.Data.IsolationLevel.ReadCommitted)
                            : CreateTransactionScope(
                                openConnectionFirst: setup == InsertSetup.ScopeOnOpenConnection),
                        before: InboxConsumerMiddlewares.Inbox.Key));
                }
            },
            enlist: setup != InsertSetup.ScopeWithoutEnlistment);
        await FailFirstInsertAsync(host);

        // act
        await PublishAndWaitAsync(host, probe, new OrderShipped(Guid.NewGuid()));

        // assert
        Assert.Equal(expectedShipments, probe.Shipments);
        Assert.Equal(1, await CountShippedOrdersAsync(host));
        Assert.Equal(expectedClaims, await CountClaimsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_RunHandlerAgain_When_RecordFailsInRawTransactionBegunInsideTheInbox()
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                AddRawTransactionBegunInsideTheInbox(builder);
            });
        await FailFirstInsertAsync(host);

        // act
        await PublishAndWaitAsync(host, probe, new OrderShipped(Guid.NewGuid()));

        // assert
        Assert.Equal(2, probe.Shipments);
        Assert.Equal(1, await CountShippedOrdersAsync(host));
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_RunHandlerAgain_When_ConnectionOfRawTransactionBreaks()
    {
        // arrange
        var probe = new Probe { ConnectionLosses = 1 };
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                builder.ConfigureMessageBus(h => h.UseConsume(
                    CreateRawTransaction(System.Data.IsolationLevel.ReadCommitted),
                    before: InboxConsumerMiddlewares.Inbox.Key));
                builder.ConfigureMessageBus(h => h.UseConsume(probe.CreateConnectionLoss()));
            });

        // act
        await PublishAndWaitAsync(host, probe, new OrderShipped(Guid.NewGuid()));

        // assert
        Assert.Equal(2, probe.Shipments);
        Assert.Equal(1, await CountShippedOrdersAsync(host));
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_RunHandlerAgain_When_AttemptsOfOneScopeHaveOwnTransactionScopes()
    {
        // arrange
        var probe = new Probe { HandlerFailures = 2 };
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                builder.ConfigureMessageBus(h => h.UseConsume(
                    CreateRetryingTransactionScope(),
                    before: InboxConsumerMiddlewares.Inbox.Key));
            });

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal(3, probe.Attempts.Count);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Theory]
    [InlineData(PipelineOrder.InboxThenTransaction)]
    [InlineData(PipelineOrder.OtherTransactionThenInboxThenTransaction)]
    public async Task Inbox_Should_FailStartup_When_RegisteredBeforeTransaction(PipelineOrder order)
    {
        // arrange
        var probe = new Probe();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StartHostAsync(probe, builder => Register(builder, order)));

        // assert
        Assert.Equal(
            "'UsePostgresInbox()' is called before 'UseTransaction()' for the DbContext "
            + "'Mocha.EntityFrameworkCore.Postgres.Tests.Helpers.TestDbContext'. "
            + "Call 'UseTransaction()' first, so that the inbox claims a message inside the "
            + "transaction.",
            exception.Message);
    }

    [Theory]
    [InlineData(PipelineOrder.OtherTransactionThenInbox)]
    [InlineData(PipelineOrder.OtherTransactionThenTransactionThenInbox)]
    public async Task Inbox_Should_FailStartup_When_OtherTransactionIsRegisteredFirst(
        PipelineOrder order)
    {
        // arrange
        var probe = new Probe();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => StartHostAsync(probe, builder => Register(builder, order)));

        // assert
        Assert.Equal(
            "'UseTransaction()' for the DbContext "
            + "'Mocha.EntityFrameworkCore.Postgres.Tests.PostgresInboxClaimTests+OtherDbContext' "
            + "is called before 'UsePostgresInbox()' for the DbContext "
            + "'Mocha.EntityFrameworkCore.Postgres.Tests.Helpers.TestDbContext', "
            + "so the inbox would record a message before that transaction commits. "
            + "Call 'UseTransaction()' for the DbContext "
            + "'Mocha.EntityFrameworkCore.Postgres.Tests.PostgresInboxClaimTests+OtherDbContext' "
            + "after 'UsePostgresInbox()', or after 'UseTransaction()' for the DbContext "
            + "'Mocha.EntityFrameworkCore.Postgres.Tests.Helpers.TestDbContext'.",
            exception.Message);
    }

    [Theory]
    [InlineData(PipelineOrder.InboxWithoutTransaction, 0)]
    [InlineData(PipelineOrder.TransactionThenInbox, 1)]
    [InlineData(PipelineOrder.InboxThenOtherTransaction, 0)]
    [InlineData(PipelineOrder.TransactionThenOtherTransactionThenInbox, 1)]
    [InlineData(PipelineOrder.SecondContextInboxBeforeItsTransaction, 1)]
    public async Task Inbox_Should_RunHandler_When_OrderIsAllowed(
        PipelineOrder order,
        int claimsSeenByHandler)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartHostAsync(probe, builder => Register(builder, order));

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Equal([new Attempt(claimsSeenByHandler, 0)], probe.Attempts);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    [Fact]
    public async Task Inbox_Should_KeepPosition_When_MiddlewareIsBetweenTransactionAndInbox()
    {
        // arrange
        var probe = new Probe();
        var inTransaction = new ConcurrentQueue<bool>();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef => ef.UseTransaction());
                builder.ConfigureMessageBus(h => h.UseConsume(CreateObserver(
                    context => inTransaction.Enqueue(IsInTransaction<TestDbContext>(context)))));
                builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                builder.ConfigureMessageBus(h => h.UseDispatch(
                    CreateFixedMessageId(),
                    before: "Serialization"));
            });
        await PublishAndWaitAsync(host, probe);

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        // inside the transaction and outside the inbox, so it sees the duplicate as well
        Assert.Equal([true, true], inTransaction);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Inbox_Should_RunHandlerOnce_When_RegisteredTwice(bool otherContext)
    {
        // arrange
        var probe = new Probe();
        await using var host = await StartHostAsync(
            probe,
            builder =>
            {
                builder.AddEntityFramework<TestDbContext>(ef =>
                {
                    ef.UseTransaction();
                    ef.UsePostgresInbox();
                });

                if (otherContext)
                {
                    builder.AddEntityFramework<OtherDbContext>(ef =>
                    {
                        ef.UseTransaction();
                        ef.UsePostgresInbox();
                    });
                }
                else
                {
                    builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
                }
            });

        // act
        await PublishAndWaitAsync(host, probe);

        // assert
        Assert.Single(probe.Attempts);
        Assert.Equal(1, await CountClaimsAsync(host));
    }

    private static ConsumerMiddlewareConfiguration CreateObserver(Action<IConsumeContext> observe)
        => new(
            (_, next) => context =>
            {
                observe(context);
                return next(context);
            },
            "Observer");

    private static ConsumerMiddlewareConfiguration CreateTransactionScope(bool openConnectionFirst)
        => new(
            (_, next) => async context =>
            {
                if (openConnectionFirst)
                {
                    var db = context.Services.GetRequiredService<TestDbContext>();
                    await db.Database.OpenConnectionAsync(context.CancellationToken);
                }

                using var scope = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
                await next(context);
                scope.Complete();
            },
            "TransactionScope");

    private static ConsumerMiddlewareConfiguration CreateEnlistedTransaction()
        => new(
            (_, next) => async context =>
            {
                var db = context.Services.GetRequiredService<TestDbContext>();
                await db.Database.OpenConnectionAsync(context.CancellationToken);

                using var transaction = new CommittableTransaction();
                db.Database.EnlistTransaction(transaction);
                await next(context);
                transaction.Commit();
            },
            "EnlistedTransaction");

    private static ConsumerMiddlewareConfiguration CreateRetryingTransactionScope()
        => new(
            (_, next) => async context =>
            {
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        using var scope = new TransactionScope(
                            TransactionScopeAsyncFlowOption.Enabled);
                        await next(context);
                        scope.Complete();
                        return;
                    }
                    catch (InvalidOperationException) when (attempt < 3)
                    {
                        // the next attempt runs in the same service scope
                    }
                }
            },
            "RetryingTransactionScope");

    private static ConsumerMiddlewareConfiguration CreateOpenConnection()
        => new(
            (_, next) => async context =>
            {
                var db = context.Services.GetRequiredService<TestDbContext>();
                await db.Database.OpenConnectionAsync(context.CancellationToken);
                await next(context);
            },
            "OpenConnection");

    private static ConsumerMiddlewareConfiguration CreateRawTransaction(
        System.Data.IsolationLevel isolationLevel)
        => new(
            (_, next) => async context =>
            {
                var db = context.Services.GetRequiredService<TestDbContext>();
                await db.Database.OpenConnectionAsync(context.CancellationToken);
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();

                await using var transaction = await connection
                    .BeginTransactionAsync(isolationLevel, context.CancellationToken);
                await next(context);
                await transaction.CommitAsync(context.CancellationToken);
            },
            "RawTransaction");

    /// <summary>
    /// Adds a transaction that begins after the inbox has looked for one and is committed outside the
    /// inbox.
    /// </summary>
    private static void AddRawTransactionBegunInsideTheInbox(IMessageBusHostBuilder builder)
    {
        NpgsqlTransaction? transaction = null;

        var commit = new ConsumerMiddlewareConfiguration(
            (_, next) => async context =>
            {
                try
                {
                    await next(context);
                    await transaction!.CommitAsync(context.CancellationToken);
                }
                finally
                {
                    if (transaction is not null)
                    {
                        await transaction.DisposeAsync();
                    }
                }
            },
            "CommitRawTransaction");
        var begin = new ConsumerMiddlewareConfiguration(
            (_, next) => async context =>
            {
                var db = context.Services.GetRequiredService<TestDbContext>();
                await db.Database.OpenConnectionAsync(context.CancellationToken);
                var connection = (NpgsqlConnection)db.Database.GetDbConnection();
                transaction = await connection.BeginTransactionAsync(context.CancellationToken);
                await next(context);
            },
            "BeginRawTransaction");

        builder.ConfigureMessageBus(h => h.UseConsume(
            commit,
            before: InboxConsumerMiddlewares.Inbox.Key));
        builder.ConfigureMessageBus(h => h.UseConsume(begin));
    }

    private static void AddInboxInSerializableTransaction(
        IMessageBusHostBuilder builder,
        SerializableTransaction transaction)
    {
        ConsumerMiddlewareConfiguration[] middlewares = transaction switch
        {
            SerializableTransaction.Scope => [CreateTransactionScope(openConnectionFirst: false)],
            SerializableTransaction.ScopeJoinedBeforeInbox =>
                [CreateTransactionScope(openConnectionFirst: false), CreateOpenConnection()],
            SerializableTransaction.Enlisted => [CreateEnlistedTransaction()],
            _ => [CreateRawTransaction(System.Data.IsolationLevel.Serializable)]
        };

        builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());

        foreach (var middleware in middlewares)
        {
            builder.ConfigureMessageBus(h => h.UseConsume(
                middleware,
                before: InboxConsumerMiddlewares.Inbox.Key));
        }
    }

    private static bool IsInTransaction<TContext>(IConsumeContext context)
        where TContext : DbContext
        => context.Services.GetRequiredService<TContext>().Database.CurrentTransaction is not null;

    private static DispatchMiddlewareConfiguration CreateMissingMessageId()
        => new(
            static (_, next) => context =>
            {
                context.MessageId = null;
                return next(context);
            },
            "MissingMessageId");

    private static ReceiveMiddlewareConfiguration CreateAssignedMessageId(
        ConcurrentQueue<string> assignedIds)
        => new(
            (_, next) => context =>
            {
                context.MessageId = Guid.NewGuid().ToString();
                assignedIds.Enqueue(context.MessageId);
                return next(context);
            },
            "AssignedMessageId");

    private static void AddInbox(IMessageBusHostBuilder builder, bool useTransaction)
        => builder.AddEntityFramework<TestDbContext>(ef =>
        {
            if (useTransaction)
            {
                ef.UseTransaction();
            }

            ef.UsePostgresInbox();
        });

    private static async Task<List<string>> GetClaimedIdsAsync(MessagingTestHost host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        var ids = await db.Set<InboxMessage>()
            .Select(static m => m.MessageId)
            .ToListAsync(TestContext.Current.CancellationToken);

        return [.. ids.Order()];
    }

    private static DispatchMiddlewareConfiguration CreateFixedMessageId()
        => new(
            static (_, next) => context =>
            {
                context.MessageId = "redelivered";
                return next(context);
            },
            "FixedMessageId");

    private static void Register(IMessageBusHostBuilder builder, PipelineOrder order)
    {
        void Transaction()
            => builder.AddEntityFramework<TestDbContext>(ef => ef.UseTransaction());
        void Inbox()
            => builder.AddEntityFramework<TestDbContext>(ef => ef.UsePostgresInbox());
        void OtherTransaction()
            => builder.AddEntityFramework<OtherDbContext>(ef => ef.UseTransaction());
        void OtherInbox()
            => builder.AddEntityFramework<OtherDbContext>(ef => ef.UsePostgresInbox());

        Action[] registrations = order switch
        {
            PipelineOrder.InboxWithoutTransaction => [Inbox],
            PipelineOrder.TransactionThenInbox => [Transaction, Inbox],
            PipelineOrder.InboxThenTransaction => [Inbox, Transaction],
            PipelineOrder.InboxThenOtherTransaction => [Inbox, OtherTransaction],
            PipelineOrder.OtherTransactionThenInbox => [OtherTransaction, Inbox],
            PipelineOrder.OtherTransactionThenInboxThenTransaction =>
                [OtherTransaction, Inbox, Transaction],
            PipelineOrder.OtherTransactionThenTransactionThenInbox =>
                [OtherTransaction, Transaction, Inbox],
            PipelineOrder.TransactionThenOtherTransactionThenInbox =>
                [Transaction, OtherTransaction, Inbox],
            _ => [Transaction, Inbox, OtherInbox, OtherTransaction]
        };

        foreach (var register in registrations)
        {
            register();
        }
    }

    private static Task PublishAndWaitAsync(MessagingTestHost host, Probe probe)
        => PublishAndWaitAsync(host, probe, new StockReserved(Guid.NewGuid()));

    private static async Task PublishAndWaitAsync<TEvent>(
        MessagingTestHost host,
        Probe probe,
        TEvent message)
        where TEvent : notnull
    {
        using var scope = host.Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        await bus.PublishAsync(message, TestContext.Current.CancellationToken);

        await WaitForCompletionAsync(probe);
    }

    private static async Task PublishBatchAndWaitAsync(
        MessagingTestHost host,
        Probe probe,
        params Guid[] orderIds)
    {
        using var scope = host.Services.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        foreach (var orderId in orderIds)
        {
            await bus.PublishAsync(
                new StockReserved(orderId),
                TestContext.Current.CancellationToken);
        }

        await WaitForCompletionAsync(probe);
    }

    /// <summary>
    /// Starts a host that handles batches of two messages, whose message ID is their order ID.
    /// </summary>
    private Task<MessagingTestHost> StartBatchHostAsync(Probe probe, bool useTransaction)
        => StartHostAsync(
            probe,
            builder =>
            {
                AddInbox(builder, useTransaction);
                builder.ConfigureMessageBus(h => h.UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        static (_, next) => context =>
                        {
                            var order = (StockReserved)context.Message!;
                            context.MessageId = order.OrderId.ToString();
                            return next(context);
                        },
                        "MessageIdFromOrder"),
                    before: "Serialization"));
            },
            batch: true,
            batchSize: 2);

    private static async Task WaitForCompletionAsync(Probe probe)
        => Assert.True(
            await probe.Completed.WaitAsync(s_timeout, TestContext.Current.CancellationToken),
            "The message was not consumed within the timeout.");

    private static async Task<int> CountShippedOrdersAsync(MessagingTestHost host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        return await db.Database
            .SqlQuery<int>($"SELECT count(DISTINCT order_id)::int AS \"Value\" FROM shipments")
            .SingleAsync(TestContext.Current.CancellationToken);
    }

    private static async Task FailFirstInsertAsync(MessagingTestHost host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        // a sequence is not rolled back, so only the very first insert fails
        await db.Database.ExecuteSqlAsync(
            $"""
            CREATE SEQUENCE inbox_inserts;
            CREATE FUNCTION fail_first_insert() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                IF nextval('inbox_inserts') = 1 THEN
                    RAISE EXCEPTION 'The insert failed.';
                END IF;
                RETURN NEW;
            END $$;
            CREATE TRIGGER fail_first_insert BEFORE INSERT ON inbox_messages
                FOR EACH ROW EXECUTE FUNCTION fail_first_insert();
            """,
            TestContext.Current.CancellationToken);
    }

    private static async Task<int> CountClaimsAsync(MessagingTestHost host)
    {
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();

        return await db.Set<InboxMessage>().CountAsync(TestContext.Current.CancellationToken);
    }

    private async Task<MessagingTestHost> StartHostAsync(
        Probe probe,
        Action<IMessageBusHostBuilder> configure,
        bool retryOnFailure = false,
        bool batch = false,
        bool enlist = true,
        int batchSize = 1)
    {
        var connectionString = await fixture.CreateDatabaseAsync();

        if (!enlist)
        {
            connectionString += ";Enlist=false";
        }

        var services = new ServiceCollection();
        services.AddSingleton(probe);
        services.AddDbContext<TestDbContext>(o =>
        {
            o.UseTestNpgsql(connectionString);

            if (retryOnFailure)
            {
                o.UseNpgsql(npgsql => npgsql.EnableRetryOnFailure());
            }
        });
        services.AddDbContext<OtherDbContext>(o => o
            .UseTestNpgsql(connectionString)
            .AddInterceptors(new FailingCommitInterceptor(probe)));

        var builder = services.AddMessageBus();

        if (batch)
        {
            builder.AddBatchHandler<StockReservedBatchHandler>(o =>
            {
                o.MaxBatchSize = batchSize;
                o.BatchTimeout = s_timeout;
            });
        }
        else
        {
            builder.AddEventHandler<StockReservedHandler>();
        }

        builder.AddEventHandler<OrderShippedHandler>();

        builder.AddResilience(p => p.On<Exception>()
            .Retry(1, TimeSpan.FromMilliseconds(1), RetryBackoffType.Constant));
        // outside the retry and everything a test puts there, so it runs once the message is consumed
        builder.ConfigureMessageBus(h => h.UseConsume(probe.CreateMiddleware(), before: "Retry"));
        configure(builder);
        builder.AddInMemory();

        var provider = services.BuildServiceProvider();

        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            await db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
            await db.Database.ExecuteSqlAsync(
                $"CREATE TABLE shipments (order_id uuid NOT NULL)",
                TestContext.Current.CancellationToken);
        }

        return await MessagingTestHost.StartAsync(provider, TestContext.Current.CancellationToken);
    }

    public sealed record StockReserved(Guid OrderId);

    public sealed record OrderShipped(Guid OrderId);

    public enum InsertSetup
    {
        NoTransaction,
        RawTransaction,
        ScopeOnOpenConnection,
        ScopeWithoutEnlistment
    }

    /// <summary>
    /// The registration order of inboxes and transactions.
    /// </summary>
    public enum PipelineOrder
    {
        InboxWithoutTransaction,
        TransactionThenInbox,
        InboxThenTransaction,
        InboxThenOtherTransaction,
        OtherTransactionThenInbox,
        OtherTransactionThenInboxThenTransaction,
        OtherTransactionThenTransactionThenInbox,
        TransactionThenOtherTransactionThenInbox,
        SecondContextInboxBeforeItsTransaction
    }

    /// <summary>
    /// A serializable transaction around the inbox.
    /// </summary>
    public enum SerializableTransaction
    {
        Scope,
        ScopeJoinedBeforeInbox,
        Enlisted,
        Raw
    }

    public sealed class OtherDbContext(DbContextOptions<OtherDbContext> options) : DbContext(options);

    /// <summary>
    /// The inbox rows a handler attempt sees through its own DbContext and through a second connection.
    /// </summary>
    private sealed record Attempt(int ClaimsSeenByHandler, int ClaimsSeenByOthers);

    private sealed class Probe
    {
        public int HandlerFailures;
        public int CommitFailures;
        public int SaveFailures;
        public int OverlappingShipments;
        public int Shipments;
        public int ConnectionLosses;
        private CancellationTokenSource? _delivery;
        private readonly TaskCompletionSource _overlap =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConcurrentQueue<Attempt> Attempts { get; } = new();

        public ConcurrentQueue<Guid> TransactionIds { get; } = new();

        public ConcurrentQueue<Guid[]> HandledOrders { get; } = new();

        public SemaphoreSlim Completed { get; } = new(0);

        public async Task HandleAsync(IServiceProvider services, CancellationToken cancellationToken)
        {
            var db = services.GetRequiredService<TestDbContext>();

            if (db.Database.CurrentTransaction is { } transaction)
            {
                TransactionIds.Enqueue(transaction.TransactionId);
            }

            var seenByHandler = await db.Set<InboxMessage>().CountAsync(cancellationToken);

            await using var scope = services.GetRequiredService<IServiceScopeFactory>().CreateAsyncScope();
            var other = scope.ServiceProvider.GetRequiredService<TestDbContext>();
            int seenByOthers;

            using (new TransactionScope(
                TransactionScopeOption.Suppress,
                TransactionScopeAsyncFlowOption.Enabled))
            {
                seenByOthers = await other.Set<InboxMessage>().CountAsync(cancellationToken);
            }

            Attempts.Enqueue(new Attempt(seenByHandler, seenByOthers));

            if (Interlocked.Decrement(ref HandlerFailures) >= 0)
            {
                throw new InvalidOperationException("The handler failed.");
            }

            _delivery?.Cancel();
        }

        public async Task ShipAsync(
            TestDbContext db,
            Guid orderId,
            CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref Shipments) == OverlappingShipments)
            {
                _overlap.SetResult();
            }

            if (OverlappingShipments > 0)
            {
                await _overlap.Task.WaitAsync(s_timeout, cancellationToken);
            }

            await db.Database.ExecuteSqlAsync(
                $"INSERT INTO shipments (order_id) VALUES ({orderId})",
                cancellationToken);
        }

        /// <summary>
        /// Cancels the consume token of a delivery as soon as its handler succeeded.
        /// </summary>
        public ConsumerMiddlewareConfiguration CreateCancellableDelivery()
            => new(
                (_, next) => async context =>
                {
                    using var delivery = CancellationTokenSource
                        .CreateLinkedTokenSource(context.CancellationToken);
                    context.CancellationToken = delivery.Token;
                    _delivery = delivery;
                    await next(context);
                },
                "CancellableDelivery");

        public ConsumerMiddlewareConfiguration CreateFailingSave()
            => new(
                (_, next) => async context =>
                {
                    await next(context);

                    if (Interlocked.Decrement(ref SaveFailures) >= 0)
                    {
                        throw new InvalidOperationException("The save failed.");
                    }
                },
                "FailingSave");

        /// <summary>
        /// Terminates the database session of a delivery after its handler.
        /// </summary>
        public ConsumerMiddlewareConfiguration CreateConnectionLoss()
            => new(
                (_, next) => async context =>
                {
                    await next(context);

                    if (Interlocked.Decrement(ref ConnectionLosses) >= 0)
                    {
                        var db = context.Services.GetRequiredService<TestDbContext>();

                        await Assert.ThrowsAnyAsync<NpgsqlException>(
                            () => db.Database.ExecuteSqlRawAsync(
                                "SELECT pg_terminate_backend(pg_backend_pid())",
                                context.CancellationToken));
                    }
                },
                "ConnectionLoss");

        public ConsumerMiddlewareConfiguration CreateMiddleware()
            => new(
                (_, next) => async context =>
                {
                    try
                    {
                        await next(context);
                    }
                    finally
                    {
                        Completed.Release();
                    }
                },
                "Completion");
    }

    private sealed class FailingCommitInterceptor(Probe probe) : DbTransactionInterceptor
    {
        public override ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (Interlocked.Decrement(ref probe.CommitFailures) >= 0)
            {
                throw new InvalidOperationException("The commit failed.");
            }

            return ValueTask.FromResult(result);
        }
    }

    private sealed class StockReservedHandler(Probe probe, IServiceProvider services)
        : IEventHandler<StockReserved>
    {
        public async ValueTask HandleAsync(StockReserved message, CancellationToken cancellationToken)
        {
            probe.HandledOrders.Enqueue([message.OrderId]);
            await probe.HandleAsync(services, cancellationToken);
        }
    }

    private sealed class OrderShippedHandler(Probe probe, TestDbContext db)
        : IEventHandler<OrderShipped>
    {
        public async ValueTask HandleAsync(OrderShipped message, CancellationToken cancellationToken)
            => await probe.ShipAsync(db, message.OrderId, cancellationToken);
    }

    private sealed class StockReservedBatchHandler(Probe probe, IServiceProvider services)
        : IBatchEventHandler<StockReserved>
    {
        public async ValueTask HandleAsync(
            IMessageBatch<StockReserved> batch,
            CancellationToken cancellationToken)
        {
            probe.HandledOrders.Enqueue([.. batch.Select(static e => e.OrderId)]);
            await probe.HandleAsync(services, cancellationToken);
        }
    }
}
