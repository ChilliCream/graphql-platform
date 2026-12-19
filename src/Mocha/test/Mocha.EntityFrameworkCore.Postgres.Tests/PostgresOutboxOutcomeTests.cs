#if NET9_0_OR_GREATER
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxOutcomeTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private const MessageDeliveryKind Staged = MessageDeliveryKind.OutboxStaged;
    private const MessageDeliveryKind Committed = MessageDeliveryKind.OutboxCommitted;
    private const MessageDeliveryKind RolledBack = MessageDeliveryKind.OutboxRolledBack;
    private const MessageDeliveryKind Unknown = MessageDeliveryKind.OutboxOutcomeUnknown;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_TransactionCommits(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await StageAsync(db, bus, stageWithContext, 1);
        var beforeCommit = harness.Observer.ByMessage();
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged]], beforeCommit);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_TransactionRollsBack(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.RollbackAsync(TestToken);

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_TransactionRollsBackToEarlierSavepoint(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await transaction.CreateSavepointAsync("a", TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.CreateSavepointAsync("b", TestToken);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        var beforeCommit = harness.Observer.ByMessage();
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged]], beforeCommit);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_TransactionRollsBackToItsOnlySavepoint(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await transaction.CreateSavepointAsync("a", TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        var beforeCommit = harness.Observer.ByMessage();
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged]], beforeCommit);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_TransactionIsDisposedWithoutCommit(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            var transaction = await db.Database.BeginTransactionAsync(TestToken);
            await StageAsync(db, bus, stageWithContext, 1);
            await transaction.DisposeAsync();
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task OutboxPublishAsync_Should_ReportRolledBack_When_MessageIsNeverSaved()
    {
        // arrange
        await using var harness = await StartAsync();
        MessageDeliveryKind[][] beforeContextIsGone;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            beforeContextIsGone = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged]], beforeContextIsGone);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_ContextIsDisposedBeforeTransaction(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);

        // act
        await scope.DisposeAsync();

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_ExternalTransactionOutlivesContext(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var transaction = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            await db.Database.UseTransactionAsync(transaction, TestToken);
            await StageAsync(db, bus, stageWithContext, 1);
        }

        var afterContextIsGone = harness.Observer.ByMessage();
        var rowsBeforeCommit = await harness.CountRowsAsync();
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Unknown]], afterContextIsGone);
        Assert.Equal(0, rowsBeforeCommit);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_PooledContextIsReturnedWithOpenTransaction(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync(pooled: true);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Database.BeginTransactionAsync(TestToken);
            await StageAsync(db, bus, stageWithContext, 1);
        }

        var afterFirstLease = harness.Observer.ByMessage();
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
            await StageAsync(db, bus, stageWithContext, 2);
            await transaction.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], afterFirstLease);
        Assert.Equal([[Staged, RolledBack], [Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_AnotherTransactionReplacesAbandonedOne(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var abandoned = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await abandoned.DisposeAsync();

        // act
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 2);
        var beforeCommit = harness.Observer.ByMessage();
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, RolledBack], [Staged]], beforeCommit);
        Assert.Equal([[Staged, RolledBack], [Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_MessageIsStagedAfterSavepointRollback(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.CreateSavepointAsync("a", TestToken);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await StageAsync(db, bus, stageWithContext, 2);
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Unknown], [Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(2, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_FullRollbackFollowsSavepointRollback(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.CreateSavepointAsync("a", TestToken);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        var beforeRollback = harness.Observer.ByMessage();
        await transaction.RollbackAsync(TestToken);

        // assert
        Assert.Equal([[Staged]], beforeRollback);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChangesAsync_Should_ReportCommitted_When_LaterSaveIsRejected(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        db.Orders.Add(new Order { Id = 1 });
        await StageAsync(db, bus, stageWithContext, 1);
        await db.SaveChangesAsync(TestToken);
        db.ChangeTracker.Clear();
        db.Orders.Add(new Order { Id = 1 });

        // act
        var exception = await Assert.ThrowsAsync<DbUpdateException>(
            () => db.SaveChangesAsync(TestToken));
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.IsType<PostgresException>(exception.InnerException);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChangesAsync_Should_ReportCommitted_When_RejectedSaveIsRetried(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        db.Orders.Add(new Order { Id = 1 });
        await StageAsync(db, bus, stageWithContext, 1);
        await db.SaveChangesAsync(TestToken);
        db.ChangeTracker.Clear();
        var duplicate = db.Orders.Add(new Order { Id = 1 });
        await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);

        // act
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestToken));
        var afterRejectedSave = harness.Observer.ByMessage();
        duplicate.State = EntityState.Detached;
        await db.SaveChangesAsync(TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged], [Staged]], afterRejectedSave);
        Assert.Equal([[Staged, Committed], [Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(2, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_SavepointRollbackFollowsRejectedSave(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await transaction.CreateSavepointAsync("a", TestToken);
        db.Orders.Add(new Order { Id = 1 });
        await StageAsync(db, bus, stageWithContext, 1);
        await db.SaveChangesAsync(TestToken);
        db.ChangeTracker.Clear();
        db.Orders.Add(new Order { Id = 1 });

        // act
        await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestToken));
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_SavepointRollbackFollowsSaveStoppedByInterceptor(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await transaction.CreateSavepointAsync("a", TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        db.Orders.Add(new Order { Id = 1 });
        harness.SaveStopper.IsStopping = true;

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => db.SaveChangesAsync(TestToken));
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal("save stopped", exception.Message);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportNoCommit_When_TransactionCommitsAfterSaveStoppedByInterceptor()
    {
        // arrange
        await using var harness = await StartAsync();
        MessageDeliveryKind[][] afterCommit;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            harness.SaveStopper.IsStopping = true;
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => db.SaveChangesAsync(TestToken));
            await transaction.CommitAsync(TestToken);
            afterCommit = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged]], afterCommit);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChangesAsync_Should_ReportCommittedOnce_When_SaveStoppedByInterceptorIsRetried(
        bool useTransaction)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = useTransaction
            ? await db.Database.BeginTransactionAsync(TestToken)
            : null;
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        harness.SaveStopper.IsStopping = true;

        // act
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestToken));
        harness.SaveStopper.IsStopping = false;
        await db.SaveChangesAsync(TestToken);
        if (transaction is not null)
        {
            await transaction.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_AllocateNoNotifications_When_NoObserverIsRegistered()
    {
        // arrange
        await using var harness = await StartAsync(observe: false);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var state = db.GetService<DbContextOutboxState>();
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await StageAsync(db, bus, stageWithContext: true, 1);
        await StageAsync(db, bus, stageWithContext: false, 2);
        await transaction.CreateSavepointAsync("a", TestToken);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await transaction.ReleaseSavepointAsync("a", TestToken);
        var beforeCommit = state.Notifications;
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Null(beforeCommit);
        Assert.Null(state.Notifications);
        Assert.Equal(2, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportStagedBeforeRowIsVisible_When_NoTransactionIsActive()
    {
        // arrange
        await using var harness = await StartAsync(requireTransaction: false);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);
        long? rowsWhenStaged = null;
        harness.Observer.OnStaged = () => rowsWhenStaged = harness.CountRows();

        // act
        await bus.PublishAsync(new OrderPlaced(1), TestToken);

        // assert
        Assert.Equal(0, rowsWhenStaged);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportRolledBack_When_InsertIsRejected()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectInsertsAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var exception = await Assert.ThrowsAsync<PostgresException>(
            async () => await bus.PublishAsync(new OrderPlaced(1), TestToken));
        var afterPublish = harness.Observer.ByMessage();
        await transaction.RollbackAsync(TestToken);

        // assert
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal([[Staged, RolledBack]], afterPublish);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_InsertIsCancelled()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var blocker = await harness.BlockInsertsAsync();
        var staged = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        harness.Observer.OnStaged = () => staged.TrySetResult();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        MessageDeliveryKind[][] afterPublish;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
            var publish = bus.PublishAsync(new OrderPlaced(1), cancellation.Token).AsTask();
            await staged.Task.WaitAsync(s_timeout, TestToken);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish);
            afterPublish = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged, Unknown]], afterPublish);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_SaveIsRejected()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectInsertsAsync();
        MessageDeliveryKind[][] afterSave;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestToken));
            afterSave = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged]], afterSave);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_SaveIsCancelled()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var blocker = await harness.BlockInsertsAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        MessageDeliveryKind[][] afterSave;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            var save = db.SaveChangesAsync(cancellation.Token);
            await cancellation.CancelAsync();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => save);
            afterSave = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged]], afterSave);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_CommitFails(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectCommitsAsync();
        MessageDeliveryKind[][] afterCommit;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
            await StageAsync(db, bus, stageWithContext, 1);
            await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(TestToken));
            afterCommit = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged, Unknown]], afterCommit);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_ImplicitTransactionCommitFails()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectCommitsAsync();
        MessageDeliveryKind[][] afterSave;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Orders.Add(new Order { Id = 1 });
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await Assert.ThrowsAsync<PostgresException>(() => db.SaveChangesAsync(TestToken));
            afterSave = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged, Unknown]], afterSave);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_AbortedTransactionCommits(
        bool stageWithContext,
        bool commitSynchronously)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);

        // act
        var exception = await Assert.ThrowsAsync<PostgresException>(
            () => db.Database.ExecuteSqlRawAsync("SELECT 1/0", TestToken));
        if (commitSynchronously)
        {
            transaction.Commit();
        }
        else
        {
            await transaction.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal(PostgresErrorCodes.DivisionByZero, exception.SqlState);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_TransactionCommitsAfterRejectedInsert()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.ExecuteAsync(
            """
            CREATE FUNCTION reject_second_row() RETURNS trigger AS $$
            BEGIN
                IF EXISTS (SELECT 1 FROM outbox_messages) THEN
                    RAISE EXCEPTION 'second row rejected';
                END IF;
                RETURN NEW;
            END $$ LANGUAGE plpgsql;
            CREATE TRIGGER reject_second_row BEFORE INSERT ON outbox_messages
                FOR EACH ROW EXECUTE FUNCTION reject_second_row();
            """);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);

        // act
        await Assert.ThrowsAsync<PostgresException>(
            async () => await bus.PublishAsync(new OrderPlaced(2), TestToken));
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Unknown], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task OutboxPublishAsync_Should_ReportRolledBack_When_DispatchThrowsAfterStaging()
    {
        // arrange
        await using var harness = await StartAsync(failAfterStaging: true);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            async () => await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken));
        await db.SaveChangesAsync(TestToken);

        // assert
        Assert.Equal("after staging", exception.Message);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_AmbientTransactionCommits(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        MessageDeliveryKind[][] beforeCompletion;

        // act
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var scope = harness.Provider.CreateAsyncScope())
            {
                var (db, bus) = Resolve(scope);
                await StageAsync(db, bus, stageWithContext, 1);
            }

            beforeCompletion = harness.Observer.ByMessage();
            transaction.Complete();
        }

        // assert
        Assert.Equal([[Staged]], beforeCompletion);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_AmbientTransactionAborts(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        MessageDeliveryKind[][] beforeCompletion;

        // act
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var scope = harness.Provider.CreateAsyncScope())
            {
                var (db, bus) = Resolve(scope);
                await StageAsync(db, bus, stageWithContext, 1);
            }

            beforeCompletion = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged]], beforeCompletion);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_AbortedAmbientTransactionCompletes(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        PostgresException exception;

        // act
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.Database.OpenConnectionAsync(TestToken);
            await StageAsync(db, bus, stageWithContext, 1);
            exception = await Assert.ThrowsAsync<PostgresException>(
                () => db.Database.ExecuteSqlRawAsync("SELECT 1/0", TestToken));
            transaction.Complete();
        }

        // assert
        Assert.Equal(PostgresErrorCodes.DivisionByZero, exception.SqlState);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    private static (OutcomeDbContext Db, IMessageBus Bus) Resolve(AsyncServiceScope scope)
        => (
            scope.ServiceProvider.GetRequiredService<OutcomeDbContext>(),
            scope.ServiceProvider.GetRequiredService<IMessageBus>());

    private static async Task StageAsync(
        OutcomeDbContext db,
        IMessageBus bus,
        bool stageWithContext,
        int orderId)
    {
        if (stageWithContext)
        {
            await db.Outbox(bus).PublishAsync(new OrderPlaced(orderId), TestToken);
            await db.SaveChangesAsync(TestToken);
        }
        else
        {
            await bus.PublishAsync(new OrderPlaced(orderId), TestToken);
        }
    }

    private async Task<Harness> StartAsync(
        bool observe = true,
        bool pooled = false,
        bool requireTransaction = true,
        bool failAfterStaging = false)
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var observer = new OutcomeObserver();
        var saveStopper = new SaveStopper();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddKeyedSingleton<IOutboxSignal>(typeof(OutcomeDbContext), new StubOutboxSignal());

        if (pooled)
        {
            services.AddDbContextPool<OutcomeDbContext>(
                o => o.UseTestNpgsql(connectionString).AddInterceptors(saveStopper));
        }
        else
        {
            services.AddDbContext<OutcomeDbContext>(
                o => o.UseTestNpgsql(connectionString).AddInterceptors(saveStopper));
        }

        var builder = services.AddMessageBus();
        builder.AddEntityFramework<OutcomeDbContext>(
            ef => ef.UsePostgresOutbox(o => o.RequireTransaction = requireTransaction));
        builder.AddEventHandler<OrderPlacedHandler>();
        builder.AddInMemory();

        if (observe)
        {
            builder.AddDiagnosticEventListener(observer);
        }

        if (failAfterStaging)
        {
            builder.ConfigureMessageBus(bus => bus.UseDispatch(
                new DispatchMiddlewareConfiguration(
                    static (_, next) => async context =>
                    {
                        await next(context);
                        throw new InvalidOperationException("after staging");
                    },
                    "FailAfterStaging")));
        }

        var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<OutcomeDbContext>();
            await db.Database.EnsureCreatedAsync(TestToken);
        }

        return new Harness(connectionString, provider, observer, saveStopper);
    }

    private sealed class Harness(
        string connectionString,
        ServiceProvider provider,
        OutcomeObserver observer,
        SaveStopper saveStopper)
        : IAsyncDisposable
    {
        private const string CountRowsSql = "SELECT COUNT(*) FROM outbox_messages";

        private readonly string _unenlisted =
            new NpgsqlConnectionStringBuilder(connectionString) { Enlist = false }.ConnectionString;

        public string ConnectionString => connectionString;

        public ServiceProvider Provider => provider;

        public OutcomeObserver Observer => observer;

        public SaveStopper SaveStopper => saveStopper;

        public async Task<long> CountRowsAsync()
        {
            await using var connection = new NpgsqlConnection(_unenlisted);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(CountRowsSql, connection);

            return (long)(await command.ExecuteScalarAsync(TestToken))!;
        }

        public long CountRows()
        {
            using var connection = new NpgsqlConnection(_unenlisted);
            connection.Open();
            using var command = new NpgsqlCommand(CountRowsSql, connection);

            return (long)command.ExecuteScalar()!;
        }

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(_unenlisted);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        public Task RejectInsertsAsync()
            => ExecuteAsync("ALTER TABLE outbox_messages ADD CONSTRAINT reject_rows CHECK (false)");

        public async Task<NpgsqlConnection> BlockInsertsAsync()
        {
            await ExecuteAsync(
                """
                CREATE FUNCTION wait_for_test() RETURNS trigger AS $$
                BEGIN
                    PERFORM pg_advisory_xact_lock(42);
                    RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER wait_before_insert BEFORE INSERT ON outbox_messages
                    FOR EACH ROW EXECUTE FUNCTION wait_for_test();
                """);
            var blocker = new NpgsqlConnection(_unenlisted);
            await blocker.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(42)", blocker);
            await command.ExecuteNonQueryAsync(TestToken);

            return blocker;
        }

        public Task RejectCommitsAsync()
            => ExecuteAsync(
                """
                CREATE FUNCTION reject_commit() RETURNS trigger AS $$
                BEGIN
                    RAISE EXCEPTION 'commit rejected';
                END $$ LANGUAGE plpgsql;
                CREATE CONSTRAINT TRIGGER reject_at_commit AFTER INSERT ON outbox_messages
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION reject_commit();
                """);

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    private sealed class OutcomeObserver
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly List<(MessageDeliveryKind Kind, string? Id)> _events = [];

        public Action? OnStaged { get; set; }

        public MessageDeliveryKind[][] ByMessage()
        {
            lock (_events)
            {
                return [.. _events.GroupBy(e => e.Id).Select(g => g.Select(e => e.Kind).ToArray())];
            }
        }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is not (Staged or Committed or RolledBack or Unknown))
            {
                return;
            }

            lock (_events)
            {
                _events.Add((delivery.Kind, delivery.Envelope?.MessageId));
            }

            if (delivery.Kind == Staged)
            {
                OnStaged?.Invoke();
            }
        }
    }

    private sealed class SaveStopper : SaveChangesInterceptor
    {
        public bool IsStopping { get; set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsStopping)
            {
                throw new InvalidOperationException("save stopped");
            }

            return new(result);
        }
    }

    public sealed class OutcomeDbContext(DbContextOptions<OutcomeDbContext> options)
        : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            modelBuilder.Entity<Order>()
                .ToTable("orders")
                .Property(o => o.Id)
                .ValueGeneratedNever();
        }
    }

    public sealed class Order
    {
        public int Id { get; set; }
    }

    public sealed record OrderPlaced(int OrderId);

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => default;
    }
}
#endif
