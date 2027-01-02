using System.Data.Common;
using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Mediator;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;
using Npgsql;
using IsolationLevel = System.Data.IsolationLevel;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxOutcomeTests(
    PostgresFixture fixture,
    PasswordPostgresResource passwordPostgres)
    : IClassFixture<PostgresFixture>, IClassFixture<PasswordPostgresResource>
{
    private const MessageDeliveryKind Staged = MessageDeliveryKind.OutboxStaged;
    private const MessageDeliveryKind Committed = MessageDeliveryKind.OutboxCommitted;
    private const MessageDeliveryKind RolledBack = MessageDeliveryKind.OutboxRolledBack;
    private const MessageDeliveryKind Unknown = MessageDeliveryKind.OutboxOutcomeUnknown;
    private const string InsertWaitsNotice = "the insert waits";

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
    public async Task PublishAsync_Should_ReportRolledBack_When_TransactionRollsBackToEarlierSavepoint(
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_TransactionRollsBackToItsOnlySavepoint(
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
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
        Assert.Null(harness.Observer.Events[^1].Exception);
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReportOutcome_When_ExternalTransactionEndsBeforeContext(
        bool stageWithContext,
        bool commits)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        MessageDeliveryKind[][] beforeContextIsGone;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await UseExternalAsync(db, connection, external);
            await StageAsync(db, bus, stageWithContext, 1);
            await (commits
                ? external.CommitAsync(TestToken)
                : external.RollbackAsync(TestToken));
            beforeContextIsGone = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged]], beforeContextIsGone);
        Assert.Equal([[Staged, commits ? Committed : RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(commits ? 1 : 0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportEachRow_When_ExternalTransactionRollsBackToSavepoint(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        MessageDeliveryKind[][] afterSavepointRollback;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            var transaction = await UseExternalAsync(db, connection, external);
            await StageAsync(db, bus, stageWithContext, 1);
            await transaction.CreateSavepointAsync("a", TestToken);
            await StageAsync(db, bus, stageWithContext, 2);
            await transaction.RollbackToSavepointAsync("a", TestToken);
            afterSavepointRollback = harness.Observer.ByMessage();
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged], [Staged, RolledBack]], afterSavepointRollback);
        Assert.Equal([[Staged, Committed], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_ExternalSerializableRollsBackToSavepoint(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(
            IsolationLevel.Serializable,
            TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            var transaction = await UseExternalAsync(db, connection, external);
            await StageAsync(db, bus, stageWithContext, 1);
            await transaction.CreateSavepointAsync("a", TestToken);
            await transaction.RollbackToSavepointAsync("a", TestToken);
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal(
            "The outbox rows cannot be read under SERIALIZABLE isolation.",
            harness.Observer.Events[^1].Exception?.Message);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_ContextUsesAnotherTransaction(
        bool anotherIsExternal)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        await using var otherConnection = new NpgsqlConnection(harness.ConnectionString);
        await otherConnection.OpenAsync(TestToken);
        await using var other = await otherConnection.BeginTransactionAsync(TestToken);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await UseExternalAsync(db, connection, external);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await external.CommitAsync(TestToken);
        await db.Database.UseTransactionAsync(null, TestToken);

        // act
        if (anotherIsExternal)
        {
            await UseExternalAsync(db, otherConnection, other);
        }
        else
        {
            await db.Database.BeginTransactionAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
    }

    [Fact]
    public async Task PublishAsync_Should_CommitAmbientTransaction_When_ContextLetsGoInsideIt()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await UseExternalAsync(db, connection, external);
        await bus.PublishAsync(new OrderPlaced(1), TestToken);
        await external.CommitAsync(TestToken);
        // A second participant would turn the commit into a prepared transaction.
        var other = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            ApplicationName = "other"
        }.ConnectionString;

        // act
        using (var ambient = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await scope.DisposeAsync();
            await using var application = new NpgsqlConnection(other);
            await application.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(
                """INSERT INTO orders ("Id") VALUES (1)""",
                application);
            await command.ExecuteNonQueryAsync(TestToken);
            ambient.Complete();
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountAsync("orders"));
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_ExternalInsertIsCancelledUnsent()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        // The staged event comes before the insert runs.
        harness.Observer.OnStaged = cancellation.Cancel;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await UseExternalAsync(db, connection, external);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () => await bus.PublishAsync(new OrderPlaced(1), cancellation.Token));
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.IsType<OperationCanceledException>(
            harness.Observer.Events[^1].Exception,
            exactMatch: false);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChanges_Should_ReportEachRow_When_ExternalTransactionRollsBackToSavepoint()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            var transaction = await UseExternalAsync(db, connection, external);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.SaveChanges();
            transaction.CreateSavepoint("a");
            await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
            db.SaveChanges();
            transaction.RollbackToSavepoint("a");
            external.Commit();
        }

        // assert
        Assert.Equal([[Staged, Committed], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChanges_Should_ReportRolledBack_When_AbortedAmbientTransactionCompletes()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);

        // act
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            db.Database.OpenConnection();
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.SaveChanges();
            Assert.Throws<PostgresException>(() => db.Database.ExecuteSqlRaw("SELECT 1/0"));
            transaction.Complete();
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_ConflictingExternalSaveCommits()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await UseExternalAsync(db, connection, external);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => db.SaveChangesAsync(TestToken));
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_CancelledExternalSaveCommits()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.AutoSavepointsEnabled = false;
            await UseExternalAsync(db, connection, external);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await CancelSaveAsync(harness, db);
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal(
            "The save was stopped before it reported an outcome.",
            harness.Observer.Events[^1].Exception?.Message);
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
        Assert.Equal([[Staged, Committed], [Staged, Committed]], harness.Observer.ByMessage());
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
    public async Task PublishAsync_Should_ReportRolledBack_When_SavepointRollbackFollowsRejectedSave(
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_SavepointRollbackFollowsSaveStoppedByInterceptor(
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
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
    public async Task PublishAsync_Should_ReportRolledBack_When_InsertIsCancelled()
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
        Assert.Equal([[Staged]], afterPublish);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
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
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_SaveIsCancelled()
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_CommitFails(bool stageWithContext)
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
        Assert.Equal([[Staged, RolledBack]], afterCommit);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_ImplicitTransactionCommitFails()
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
        Assert.Equal([[Staged]], afterSave);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_AbortedTransactionCommits(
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportRolledBack_When_TransactionCommitsAfterRejectedInsert()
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
        Assert.Equal([[Staged, RolledBack], [Staged, RolledBack]], harness.Observer.ByMessage());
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
    public async Task PublishAsync_Should_ReportRolledBack_When_AbortedAmbientTransactionCompletes(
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
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_AmbientSaveIsCancelled()
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var scope = harness.Provider.CreateAsyncScope())
            {
                var (db, bus) = Resolve(scope);
                await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
                await CancelSaveAsync(harness, db);
            }

            transaction.Complete();
        }

        // assert
        Assert.Equal(
            "The save was stopped before it reported an outcome.",
            harness.Observer.Events[^1].Exception?.Message);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_AmbientTransactionIsInDoubt(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        // Only the connection that commits gives up quickly on a server that does not answer.
        var impatient = new NpgsqlConnectionStringBuilder(harness.ConnectionString)
        {
            CommandTimeout = 3
        }.ConnectionString;
        await using var blocker = await harness.BlockInsertsAsync(
            ignoresCancellation: true,
            atCommit: true);

        // act
        var failure = await Record.ExceptionAsync(
            async () =>
            {
                using var transaction =
                    new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);
                await using var scope = harness.Provider.CreateAsyncScope();
                var (db, bus) = Resolve(scope);
                db.Database.SetConnectionString(impatient);
                await StageAsync(db, bus, stageWithContext, 1);
                transaction.Complete();
            });
        await Harness.WaitForBlockedInsertAsync(blocker);

        // assert
        Assert.IsType<TransactionInDoubtException>(failure);
        Assert.Equal(
            "The transaction ended in doubt.",
            harness.Observer.Events[^1].Exception?.Message);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
    }

    [Theory]
    [InlineData(ConnectionConfiguration.ConnectionString, false)]
    [InlineData(ConnectionConfiguration.ConnectionString, true)]
    [InlineData(ConnectionConfiguration.DataSource, false)]
    [InlineData(ConnectionConfiguration.DataSource, true)]
    [InlineData(ConnectionConfiguration.PeriodicPasswordProvider, false)]
    [InlineData(ConnectionConfiguration.PeriodicPasswordProvider, true)]
    [InlineData(ConnectionConfiguration.AsyncPasswordProvider, false)]
    [InlineData(ConnectionConfiguration.AsyncPasswordProvider, true)]
    public async Task PublishAsync_Should_ReportCommitted_When_ContextUsesPasswordAuthentication(
        ConnectionConfiguration configuration,
        bool isAmbient)
    {
        // arrange
        var database = $"outcome_{Guid.NewGuid():N}";
        await passwordPostgres.CreateDatabaseAsync(database);
        var connectionString = passwordPostgres.GetConnectionString(database);
        await using var dataSource = configuration.CreateDataSource(connectionString);
        await using var harness = await StartAsync(
            connectionString: connectionString,
            dataSource: configuration == ConnectionConfiguration.ConnectionString
                ? null
                : dataSource);

        // act
        await CommitWithoutEntityFrameworkAsync(harness, isAmbient);

        // assert
        Assert.False(
            new NpgsqlConnectionStringBuilder(connectionString)
                .ShouldSerialize("Persist Security Info"));
        Assert.Null(harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_TransactionIdCannotBeRead(
        bool isAmbient)
    {
        // arrange
        await using var harness = await StartAsync(
            configureConnection: b => b.SearchPath = "public,pg_catalog");
        await harness.ExecuteAsync(
            """
            CREATE FUNCTION public.txid_current() RETURNS bigint AS $$
            BEGIN
                RAISE EXCEPTION 'no transaction id';
            END $$ LANGUAGE plpgsql;
            """);

        // act
        await CommitWithoutEntityFrameworkAsync(harness, isAmbient);

        // assert
        Assert.IsType<PostgresException>(harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, "RAISE EXCEPTION 'no status'")]
    [InlineData(true, "RAISE EXCEPTION 'no status'")]
    [InlineData(false, "RETURN NULL")]
    [InlineData(true, "RETURN NULL")]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_DatabaseCannotTellTheStatus(
        bool isAmbient,
        string body)
    {
        // arrange
        await using var harness = await StartAsync(
            configureConnection: b => b.SearchPath = "public,pg_catalog");
        await harness.ExecuteAsync(
            $"""
            CREATE FUNCTION public.txid_status(bigint) RETURNS text AS $$
            BEGIN
                {body};
            END $$ LANGUAGE plpgsql;
            """);

        // act
        await CommitWithoutEntityFrameworkAsync(harness, isAmbient);

        // assert
        Assert.NotNull(harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false, 0)]
    [InlineData(false, true, 0)]
    [InlineData(true, false, 2)]
    [InlineData(true, true, 2)]
    public async Task PublishAsync_Should_AskAboutTheTransaction_Only_When_AnObserverIsRegistered(
        bool observe,
        bool isAmbient,
        long expectedCalls)
    {
        // arrange
        await using var harness = await StartAsync(
            observe: observe,
            configureConnection: b => b.SearchPath = "public,pg_catalog");
        await harness.RecordTransactionQuestionsAsync();

        // act
        await CommitWithoutEntityFrameworkAsync(harness, isAmbient);

        // assert
        Assert.Equal(expectedCalls, await harness.CountAsync("calls"));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_AskOnce_When_TransactionHasSeveralRows(
        bool stageWithContext,
        bool isAmbient)
    {
        // arrange
        await using var harness = await StartAsync(
            configureConnection: b => b.SearchPath = "public,pg_catalog");
        await harness.RecordTransactionQuestionsAsync();

        // act
        await CommitWithoutEntityFrameworkAsync(
            harness,
            isAmbient,
            async (db, bus) =>
            {
                await StageAsync(db, bus, stageWithContext, 1);
                await StageAsync(db, bus, stageWithContext, 2);
            });

        // assert
        // The application can replace an external transaction, so its id is read per write.
        Assert.Equal(isAmbient ? 1 : 2, await harness.CountAsync("calls WHERE name = 'id'"));
        Assert.Equal(1, await harness.CountAsync("calls WHERE name = 'status'"));
        Assert.Equal([[Staged, Committed], [Staged, Committed]], harness.Observer.ByMessage());
    }

    [Fact]
    public async Task PublishAsync_Should_AskOncePerTransaction_When_AmbientTransactionIsSuspended()
    {
        // arrange
        await using var harness = await StartAsync(
            configureConnection: b => b.SearchPath = "public,pg_catalog");
        await harness.RecordTransactionQuestionsAsync();

        // act
        await CommitWithoutEntityFrameworkAsync(
            harness,
            isAmbient: true,
            async (_, bus) =>
            {
                await bus.PublishAsync(new OrderPlaced(1), TestToken);

                using (var inner = new TransactionScope(
                    TransactionScopeOption.RequiresNew,
                    TransactionScopeAsyncFlowOption.Enabled))
                {
                    await bus.PublishAsync(new OrderPlaced(2), TestToken);
                    inner.Complete();
                }

                await bus.PublishAsync(new OrderPlaced(3), TestToken);
            });

        // assert
        Assert.Equal(2, await harness.CountAsync("calls WHERE name = 'id'"));
        Assert.Equal(2, await harness.CountAsync("calls WHERE name = 'status'"));
        Assert.Equal(
            [[Staged, Committed], [Staged, Committed], [Staged, Committed]],
            harness.Observer.ByMessage());
    }

    [Fact]
    public async Task PublishAsync_Should_AskAboutEachTransaction_When_AmbientTransactionsFollow()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        using (var first = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await bus.PublishAsync(new OrderPlaced(1), TestToken);
            first.Complete();
        }

        // act
        using (var second = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.Database.OpenConnectionAsync(TestToken);
            await bus.PublishAsync(new OrderPlaced(2), TestToken);
            await Assert.ThrowsAsync<PostgresException>(
                () => db.Database.ExecuteSqlRawAsync("SELECT 1/0", TestToken));
            second.Complete();
        }

        // assert
        Assert.Equal([[Staged, Committed], [Staged, RolledBack]], harness.Observer.ByMessage());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportCommitted_When_AmbientTransactionLeavesAbort()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);

        // act
        using (var transaction = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await db.Database.OpenConnectionAsync(TestToken);
            await db.Database.ExecuteSqlRawAsync("SAVEPOINT a", TestToken);
            await Assert.ThrowsAsync<PostgresException>(
                () => db.Database.ExecuteSqlRawAsync("SELECT 1/0", TestToken));
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestToken));
            await db.Database.ExecuteSqlRawAsync("ROLLBACK TO SAVEPOINT a", TestToken);
            await db.SaveChangesAsync(TestToken);
            transaction.Complete();
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_AskAgain_When_ContextUsesReleasedTransactionAgain()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await UseExternalAsync(db, connection, external);
            await bus.PublishAsync(new OrderPlaced(1), TestToken);
            await db.Database.UseTransactionAsync(null, TestToken);
            await db.Database.UseTransactionAsync(external, TestToken);
            await bus.PublishAsync(new OrderPlaced(2), TestToken);
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Unknown], [Staged, Committed]], harness.Observer.ByMessage());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SaveChanges_Should_ReportCommitted_When_InterceptorPublishesDuringSave(
        bool isAmbient,
        bool synchronously)
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await CommitWithoutEntityFrameworkAsync(
            harness,
            isAmbient,
            async (db, bus) =>
            {
                db.Orders.Add(new Order { Id = 1 });
                harness.SaveStopper.OnSaving =
                    () => db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
                await SaveAsync(db, synchronously);
            });

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportEachRow_When_SavepointUsesEndedExternalTransaction()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            var transaction = await UseExternalAsync(db, connection, external);
            await bus.PublishAsync(new OrderPlaced(1), TestToken);
            await external.CommitAsync(TestToken);
            // The relay sends and deletes the committed row.
            await harness.ExecuteAsync("DELETE FROM outbox_messages");
            // EF Core keeps its transaction, and does not see that the database has another one.
            await using var second = await connection.BeginTransactionAsync(TestToken);
            await transaction.CreateSavepointAsync("a", TestToken);
            await transaction.RollbackToSavepointAsync("a", TestToken);
            await bus.PublishAsync(new OrderPlaced(2), TestToken);
            await second.RollbackAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Committed], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRowId_When_TransactionCommits(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.CommitAsync(TestToken);

        // assert
        var rowId = await harness.ReadRowIdAsync();
        Assert.Equal(
            [(Staged, rowId), (Committed, rowId)],
            harness.Observer.Events.Select(e => (e.Kind, e.RowId!.Value)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportEachRow_When_SavepointRollbackKeepsTheFirstRow(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.CreateSavepointAsync("a", TestToken);
        await StageAsync(db, bus, stageWithContext, 2);

        // act
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        var kept = await harness.ReadRowIdAsync();
        var events = harness.Observer.Events;
        var discarded = events[1].RowId!.Value;
        Assert.NotEqual(kept, discarded);
        Assert.Equal(
            [(Staged, kept), (Staged, discarded), (Committed, kept), (RolledBack, discarded)],
            events.Select(e => (e.Kind, e.RowId!.Value)));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_ConnectionIsLostDuringCommit(
        bool stageWithContext,
        bool commitSynchronously)
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.TerminateCommitsAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);

        // act
        var failure = await Record.ExceptionAsync(
            () => CommitAsync(transaction, commitSynchronously));

        // assert
        var events = harness.Observer.Events;
        Assert.NotNull(failure);
        Assert.Same(failure, events[^1].Exception);
        Assert.Equal(events[0].RowId, events[^1].RowId);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_ConnectionIsLostDuringSave(
        bool usesImplicitTransaction)
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.TerminateCommitsAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            if (usesImplicitTransaction)
            {
                db.Orders.Add(new Order { Id = 1 });
            }

            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync(TestToken));
        }

        // assert
        Assert.NotNull(harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportCommittedOnce_When_LostCommitIsRetriedByStrategy()
    {
        // arrange
        await using var harness = await StartAsync(retryOnFailure: true);
        await harness.TerminateCommitsAsync(onlyFirst: true);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Orders.Add(new Order { Id = 1 });
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);

        // act
        await db.SaveChangesAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportCommittedOnce_When_RejectedImplicitCommitIsSavedAgain()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectCommitsAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Orders.Add(new Order { Id = 1 });
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        await Assert.ThrowsAsync<PostgresException>(() => db.SaveChangesAsync(TestToken));
        await harness.ExecuteAsync("DROP TRIGGER reject_at_commit ON outbox_messages");

        // act
        await db.SaveChangesAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_ConnectionIsLostBeforeCommit(
        bool stageWithContext,
        bool commitSynchronously)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await harness.TerminateBackendAsync(db);

        // act
        var failure = await Record.ExceptionAsync(
            () => CommitAsync(transaction, commitSynchronously));

        // assert
        Assert.NotNull(failure);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_RollbackFails(bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await harness.TerminateBackendAsync(db);

        // act
        var failure = await Record.ExceptionAsync(() => transaction.RollbackAsync(TestToken));

        // assert
        Assert.NotNull(failure);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_CommitFollowsCancelledCommit(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => transaction.CommitAsync(new CancellationToken(canceled: true)));
        var afterCancelledCommit = harness.Observer.ByMessage();

        // act
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged]], afterCancelledCommit);
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SaveChanges_Should_ReportCommitted_When_CancelledSaveWroteTheRow(
        bool useTransaction,
        bool saveSynchronously)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Database.AutoSavepointsEnabled = false;
        await using var transaction = useTransaction
            ? await db.Database.BeginTransactionAsync(TestToken)
            : null;
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        harness.CommandStopper.OnExecuted = () =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        };

        // act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            if (saveSynchronously)
            {
                db.SaveChanges();
            }
            else
            {
                await db.SaveChangesAsync(cancellation.Token);
            }
        });
        if (transaction is not null)
        {
            await transaction.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportRolledBack_When_InsertWithoutTransactionIsCancelled()
    {
        // arrange
        await using var harness = await StartAsync(requireTransaction: false);
        await using var blocker = await harness.BlockInsertsAsync();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ((NpgsqlConnection)db.Database.GetDbConnection()).Notice += (_, _) => blocked.TrySetResult();
        var publish = bus.PublishAsync(new OrderPlaced(1), cancellation.Token).AsTask();
        // The server runs the insert, so it answers the cancellation.
        await blocked.Task.WaitAsync(s_timeout, TestToken);

        // act
        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => publish);

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_ConnectionIsLostDuringInsert()
    {
        // arrange
        await using var harness = await StartAsync(requireTransaction: false);
        await harness.TerminateInsertsAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);

        // act
        var failure = await Record.ExceptionAsync(
            async () => await bus.PublishAsync(new OrderPlaced(1), TestToken));

        // assert
        Assert.NotNull(failure);
        Assert.Same(failure, harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task UseTransaction_Should_ReportRolledBack_When_HandlerFailsAfterCancellation()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var consume = EntityFrameworkTransactionConsumeMiddleware
            .Create(typeof(OutcomeDbContext))
            .Middleware(
                null!,
                async _ =>
                {
                    await bus.PublishAsync(new OrderPlaced(1), cancellation.Token);
                    await cancellation.CancelAsync();
                    throw new InvalidOperationException("handler failed");
                });
        var context = new ReceiveContext
        {
            Services = scope.ServiceProvider,
            CancellationToken = cancellation.Token
        };

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => consume(context).AsTask());

        // assert
        Assert.Equal("handler failed", exception.Message);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_ReportRolledBack_When_CommandFailsAfterCancellation(
        bool retryOnFailure)
    {
        // arrange
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        await using var harness = await StartAsync(
            retryOnFailure: retryOnFailure,
            configure: services =>
            {
                services.AddSingleton(cancellation);
                services.AddTransient<CancelledOrderHandler>();
                services
                    .AddMediator()
                    .UseEntityFrameworkTransactions<OutcomeDbContext>()
                    .ConfigureMediator(b => b.AddHandler<CancelledOrderHandler>());
            });
        await using var scope = harness.Provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => mediator.SendAsync(new PlaceCancelledOrder(), cancellation.Token).AsTask());

        // assert
        Assert.Equal("handler failed", exception.Message);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_RowIsWrittenDuringCommit(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        harness.CommitHook.OnCommitting = () => StageAsync(db, bus, stageWithContext, 2);

        // act
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Committed], [Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(2, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_ConnectionIsLostAfterWriteInCommit(
        bool stageWithContext,
        bool writesBeforeCommit)
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.TerminateCommitsAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        if (writesBeforeCommit)
        {
            await StageAsync(db, bus, stageWithContext, 1);
        }

        harness.CommitHook.OnCommitting = () => StageAsync(db, bus, stageWithContext, 2);

        // act
        var failure = await Record.ExceptionAsync(() => transaction.CommitAsync(TestToken));

        // assert
        var outcomes = harness.Observer.Events.Where(e => e.Kind != Staged).ToArray();
        Assert.NotNull(failure);
        Assert.Equal(writesBeforeCommit ? 2 : 1, outcomes.Length);
        Assert.All(outcomes, e => Assert.Equal((Unknown, failure), (e.Kind, e.Exception)));
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportCommitted_When_StoppedSaveIsRetriedDuringCommit()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        harness.SaveStopper.IsStopping = true;
        await Assert.ThrowsAsync<InvalidOperationException>(() => db.SaveChangesAsync(TestToken));
        harness.SaveStopper.IsStopping = false;
        harness.CommitHook.OnCommitting = () => db.SaveChangesAsync(TestToken);

        // act
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SaveChangesAsync_Should_ReportCommittedOnce_When_FailedExternalSaveIsRetried(
        bool isCancelled,
        bool useSecondTransaction)
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.ExecuteAsync("""INSERT INTO orders ("Id") VALUES (1)""");
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Database.SetDbConnection(connection);
        await db.Database.UseTransactionAsync(external, TestToken);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        if (isCancelled)
        {
            await CancelSaveAsync(harness, db);
        }
        else
        {
            var duplicate = db.Orders.Add(new Order { Id = 1 });
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestToken));
            duplicate.State = EntityState.Detached;
        }

        await db.Database.UseTransactionAsync(null, TestToken);
        await external.RollbackAsync(TestToken);

        // act
        await using var second = useSecondTransaction
            ? await db.Database.BeginTransactionAsync(TestToken)
            : null;
        await db.SaveChangesAsync(TestToken);
        if (second is not null)
        {
            await second.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_ExternalSaveIsRejected()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectInsertsAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            await db.Database.UseTransactionAsync(external, TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync(TestToken));
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_ExternalConnectionIsLost()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.TerminateInsertsAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            await db.Database.UseTransactionAsync(external, TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync(TestToken));
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_CancellationIsNotAnswered(
        bool usesImplicitTransaction,
        bool holdsConnection)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var blocker = await harness.BlockInsertsAsync(
            ignoresCancellation: true,
            atCommit: usesImplicitTransaction);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var blocked = WaitForNoticeAsync(db);
        if (holdsConnection)
        {
            await db.Database.OpenConnectionAsync(TestToken);
        }

        if (usesImplicitTransaction)
        {
            db.Orders.Add(new Order { Id = 1 });
        }

        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        var save = db.SaveChangesAsync(cancellation.Token);
        await blocked;

        // act
        await cancellation.CancelAsync();
        var failure = await Record.ExceptionAsync(() => save);
        await Harness.WaitForBlockedInsertAsync(blocker);

        // assert
        Assert.Multiple(
            () => Assert.True(ServerDidNotAnswer(failure), failure?.ToString()),
            () => Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage()),
            () => Assert.NotNull(harness.Observer.Events[^1].Exception));
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportOutcomeUnknown_When_CancellationIsNotAnswered(
        bool holdsConnection)
    {
        // arrange
        await using var harness = await StartAsync(requireTransaction: false);
        await using var blocker = await harness.BlockInsertsAsync(ignoresCancellation: true);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var blocked = WaitForNoticeAsync(db);
        if (holdsConnection)
        {
            await db.Database.OpenConnectionAsync(TestToken);
        }

        var publish = bus.PublishAsync(new OrderPlaced(1), cancellation.Token).AsTask();
        await blocked;

        // act
        await cancellation.CancelAsync();
        var failure = await Record.ExceptionAsync(() => publish);
        await Harness.WaitForBlockedInsertAsync(blocker);

        // assert
        Assert.Multiple(
            () => Assert.True(ServerDidNotAnswer(failure), failure?.ToString()),
            () => Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage()),
            () => Assert.NotNull(harness.Observer.Events[^1].Exception));
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportCommitted_When_SerializableTransactionsInterleave(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var seedScope = harness.Provider.CreateAsyncScope();
        var (seed, seedBus) = Resolve(seedScope);
        await StageInTransactionAsync(seed, seedBus, stageWithContext);
        await harness.ExecuteAsync("ANALYZE outbox_messages");
        await using var firstScope = harness.Provider.CreateAsyncScope();
        await using var secondScope = harness.Provider.CreateAsyncScope();
        var (firstDb, firstBus) = Resolve(firstScope);
        var (secondDb, secondBus) = Resolve(secondScope);
        await using var first = await firstDb.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            TestToken);
        await using var second = await secondDb.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            TestToken);
        await StageAsync(firstDb, firstBus, stageWithContext, 2);
        await StageAsync(secondDb, secondBus, stageWithContext, 3);
        // The first transaction commits between the question and the commit of the second one.
        harness.CommitHook.OnCommitting = () => first.CommitAsync(TestToken);

        // act
        await second.CommitAsync(TestToken);

        // assert
        Assert.Equal(
            [[Staged, Committed], [Staged, Committed], [Staged, Committed]],
            harness.Observer.ByMessage());
        Assert.Equal(3, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportNoCommit_When_SerializableSaveWasStopped()
    {
        // arrange
        await using var harness = await StartAsync();
        MessageDeliveryKind[][] afterCommit;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                TestToken);
            await StageAsync(db, bus, stageWithContext: false, 1);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
            harness.SaveStopper.IsStopping = true;
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => db.SaveChangesAsync(TestToken));
            await transaction.CommitAsync(TestToken);
            afterCommit = harness.Observer.ByMessage();
        }

        // assert
        Assert.Equal([[Staged, Committed], [Staged]], afterCommit);
        Assert.Equal([[Staged, Committed], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_ReportRolledBack_When_AbortedSerializableTransactionCommits(
        bool stageWithContext)
    {
        // arrange
        await using var harness = await StartAsync();
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(
            IsolationLevel.Serializable,
            TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await Assert.ThrowsAsync<PostgresException>(
            () => db.Database.ExecuteSqlRawAsync("SELECT 1 / 0", TestToken));

        // act
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(null, true)]
    [InlineData(IsolationLevel.ReadCommitted, false)]
    [InlineData(IsolationLevel.ReadCommitted, true)]
    [InlineData(IsolationLevel.Serializable, false)]
    [InlineData(IsolationLevel.Serializable, true)]
    public async Task SaveChanges_Should_ReportCommittedOnce_When_ConflictIsSuppressed(
        IsolationLevel? isolationLevel,
        bool synchronously)
    {
        // arrange
        await using var harness = await StartAsync();
        harness.ConflictSuppressor.IsSuppressing = true;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = isolationLevel is { } level
                ? await db.Database.BeginTransactionAsync(level, TestToken)
                : null;
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.Orders.Remove(new Order { Id = 99 });
            await SaveAsync(db, synchronously);
            if (transaction is not null)
            {
                await CommitAsync(transaction, synchronously);
            }
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChanges_Should_ReportRolledBack_When_ConflictIsThrownWithoutTransaction(
        bool synchronously)
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => SaveAsync(db, synchronously));
        }

        // assert
        Assert.Null(harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChanges_Should_ReportCommittedOnce_When_ConflictingSaveIsRepeated(
        bool synchronously)
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            var missing = db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => SaveAsync(db, synchronously));
            missing.State = EntityState.Detached;
            await SaveAsync(db, synchronously);
        }

        // assert
        Assert.Equal([[Staged, Committed]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SaveChanges_Should_ReportOutcomeUnknown_When_SerializableSaveConflicts(
        bool synchronously)
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            // Without savepoints, only the conflict makes the written row uncertain.
            db.Database.AutoSavepointsEnabled = false;
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                TestToken);
            await bus.PublishAsync(new OrderPlaced(1), TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
            db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => SaveAsync(db, synchronously));
            await CommitAsync(transaction, synchronously);
        }

        // assert
        Assert.Equal([[Staged, Unknown], [Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(2, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_ConflictFollowsLostCommit()
    {
        // arrange
        await using var harness = await StartAsync(retryOnFailure: true);
        await harness.ExecuteAsync("""INSERT INTO orders ("Id") VALUES (1)""");
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Orders.Remove(new Order { Id = 1 });
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        harness.CommitHook.OnCommitting = async () =>
        {
            await harness.TerminateBackendAsync(db);
            await harness.ExecuteAsync("DELETE FROM orders");
        };

        // act
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => db.SaveChangesAsync(TestToken));
        await scope.DisposeAsync();

        // assert
        Assert.NotNull(harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_SerializableSaveFollowsConflict()
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.AutoSavepointsEnabled = false;
            await using var transaction = await db.Database.BeginTransactionAsync(
                IsolationLevel.Serializable,
                TestToken);
            await bus.PublishAsync(new OrderPlaced(1), TestToken);
            var missing = db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => db.SaveChangesAsync(TestToken));
            missing.State = EntityState.Detached;
            await db.SaveChangesAsync(TestToken);
            await transaction.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportConflict_When_ExternalTransactionIsAbandoned()
    {
        // arrange
        await using var harness = await StartAsync();
        await using var connection = new NpgsqlConnection(harness.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        db.Database.SetDbConnection(connection);
        // Without savepoints, the conflicting save leaves its row in the transaction.
        db.Database.AutoSavepointsEnabled = false;
        await db.Database.UseTransactionAsync(external, TestToken);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        db.Orders.Remove(new Order { Id = 99 });
        var conflict = await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => db.SaveChangesAsync(TestToken));
        await db.Database.UseTransactionAsync(null, TestToken);
        // The external transaction stays open, so the database cannot tell its outcome.
        db.Database.SetDbConnection(new NpgsqlConnection(harness.ConnectionString), true);

        // act
        // The context lets go of the external transaction when it starts another one.
        await using var second = await db.Database.BeginTransactionAsync(TestToken);
        await bus.PublishAsync(new OrderPlaced(2), TestToken);
        await scope.DisposeAsync();

        // assert
        var unknown = Assert.Single(harness.Observer.Events, e => e.Kind == Unknown);
        Assert.Same(conflict, unknown.Exception);
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportRolledBack_When_CommitIsRejectedAfterSuppressedConflict()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.RejectCommitsAsync();
        harness.ConflictSuppressor.IsSuppressing = true;

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<PostgresException>(() => db.SaveChangesAsync(TestToken));
        }

        // assert
        Assert.Equal([[Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportCommittedOnce_When_ForeignCommitIsLostAfterConflict()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.TerminateCommitsAsync(onlyFirst: true);
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        var missing = db.Orders.Remove(new Order { Id = 99 });
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
            () => db.SaveChangesAsync(TestToken));
        missing.State = EntityState.Detached;
        await using (var transaction = await db.Database.BeginTransactionAsync(TestToken))
        {
            await bus.PublishAsync(new OrderPlaced(2), TestToken);
            await Assert.ThrowsAnyAsync<Exception>(() => transaction.CommitAsync(TestToken));
        }

        // act
        await db.SaveChangesAsync(TestToken);

        // assert
        Assert.Equal([[Staged, Committed], [Staged, Unknown]], harness.Observer.ByMessage());
        Assert.Equal(1, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task SaveChangesAsync_Should_ReportOutcomeUnknown_When_CommitIsLostAfterSuppressedConflict()
    {
        // arrange
        await using var harness = await StartAsync();
        await harness.TerminateCommitsAsync();
        harness.ConflictSuppressor.IsSuppressing = true;
        await using var scope = harness.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
        db.Orders.Remove(new Order { Id = 99 });

        // act
        var failure = await Record.ExceptionAsync(() => db.SaveChangesAsync(TestToken));
        await scope.DisposeAsync();

        // assert
        Assert.NotNull(failure);
        Assert.Same(failure!.InnerException ?? failure, harness.Observer.Events[^1].Exception);
        Assert.Equal([[Staged, Unknown]], harness.Observer.ByMessage());
    }

    [Fact]
    public async Task OutboxPublishAsync_Should_ReportRolledBack_When_NoSaveFollowsCommittedConflict()
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
            db.Orders.Remove(new Order { Id = 99 });
            await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                () => db.SaveChangesAsync(TestToken));
            await transaction.CommitAsync(TestToken);
            await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
        }

        // assert
        Assert.Equal([[Staged, RolledBack], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    [Fact]
    public async Task OutboxPublishAsync_Should_ReportRolledBack_When_ConflictingTransactionWasDisposed()
    {
        // arrange
        await using var harness = await StartAsync();

        // act
        await using (var scope = harness.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            await using (await db.Database.BeginTransactionAsync(TestToken))
            {
                await db.Outbox(bus).PublishAsync(new OrderPlaced(1), TestToken);
                db.Orders.Remove(new Order { Id = 99 });
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(
                    () => db.SaveChangesAsync(TestToken));
            }

            await db.Outbox(bus).PublishAsync(new OrderPlaced(2), TestToken);
        }

        // assert
        Assert.Equal([[Staged, RolledBack], [Staged, RolledBack]], harness.Observer.ByMessage());
        Assert.Equal(0, await harness.CountRowsAsync());
    }

    private static async Task<IDbContextTransaction> UseExternalAsync(
        OutcomeDbContext db,
        NpgsqlConnection connection,
        NpgsqlTransaction external)
    {
        db.Database.SetDbConnection(connection);

        return (await db.Database.UseTransactionAsync(external, TestToken))!;
    }

    // Publishes in a transaction of which EF Core does not see the commit.
    private static Task CommitWithoutEntityFrameworkAsync(Harness harness, bool isAmbient)
        => CommitWithoutEntityFrameworkAsync(
            harness,
            isAmbient,
            async (_, bus) => await bus.PublishAsync(new OrderPlaced(1), TestToken));

    private static async Task CommitWithoutEntityFrameworkAsync(
        Harness harness,
        bool isAmbient,
        Func<OutcomeDbContext, IMessageBus, Task> write)
    {
        if (isAmbient)
        {
            using var ambient = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled);

            await using (var scope = harness.Provider.CreateAsyncScope())
            {
                var (db, bus) = Resolve(scope);
                await write(db, bus);
            }

            ambient.Complete();
        }
        else
        {
            await using var scope = harness.Provider.CreateAsyncScope();
            var (db, bus) = Resolve(scope);
            await db.Database.OpenConnectionAsync(TestToken);
            var connection = (NpgsqlConnection)db.Database.GetDbConnection();
            await using var external = await connection.BeginTransactionAsync(TestToken);
            await db.Database.UseTransactionAsync(external, TestToken);
            await write(db, bus);
            await external.CommitAsync(TestToken);
        }
    }

    private static async Task SaveAsync(OutcomeDbContext db, bool synchronously)
    {
        if (synchronously)
        {
            db.SaveChanges();
        }
        else
        {
            await db.SaveChangesAsync(TestToken);
        }
    }

    private static async Task StageInTransactionAsync(
        OutcomeDbContext db,
        IMessageBus bus,
        bool stageWithContext)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await StageAsync(db, bus, stageWithContext, 1);
        await transaction.CommitAsync(TestToken);
    }

    // Cancels the save after the server ran its command.
    private static async Task CancelSaveAsync(Harness harness, OutcomeDbContext db)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        harness.CommandStopper.OnExecuted = () =>
        {
            cancellation.Cancel();
            cancellation.Token.ThrowIfCancellationRequested();
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => db.SaveChangesAsync(cancellation.Token));
        harness.CommandStopper.OnExecuted = null;
    }

    // Npgsql gives up on a cancellation that the server does not answer and says so with a timeout.
    private static bool ServerDidNotAnswer(Exception? failure)
        => failure is OperationCanceledException { InnerException: TimeoutException };

    private static Task WaitForNoticeAsync(OutcomeDbContext db)
    {
        var notice = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        ((NpgsqlConnection)db.Database.GetDbConnection()).Notice += (_, e) =>
        {
            if (e.Notice.MessageText == InsertWaitsNotice)
            {
                notice.TrySetResult();
            }
        };

        return notice.Task.WaitAsync(s_timeout, TestToken);
    }

    private static async Task CommitAsync(IDbContextTransaction transaction, bool synchronously)
    {
        if (synchronously)
        {
            transaction.Commit();
        }
        else
        {
            await transaction.CommitAsync(TestToken);
        }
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
        bool failAfterStaging = false,
        bool retryOnFailure = false,
        Action<IServiceCollection>? configure = null,
        Action<NpgsqlConnectionStringBuilder>? configureConnection = null,
        string? connectionString = null,
        NpgsqlDataSource? dataSource = null)
    {
        connectionString ??= await fixture.CreateDatabaseAsync();
        if (configureConnection is not null)
        {
            var connection = new NpgsqlConnectionStringBuilder(connectionString);
            configureConnection(connection);
            connectionString = connection.ConnectionString;
        }

        var observer = new OutcomeObserver();
        var saveStopper = new SaveStopper();
        var commandStopper = new CommandStopper();
        var commitHook = new CommitHook();
        var conflictSuppressor = new ConflictSuppressor();
        var services = new ServiceCollection();
        configure?.Invoke(services);
        services.AddLogging();
        services.AddKeyedSingleton<IOutboxSignal>(typeof(OutcomeDbContext), new StubOutboxSignal());

        void ConfigureDbContext(DbContextOptionsBuilder options)
        {
            options
                .UseTestNpgsql(connectionString)
                .AddInterceptors(saveStopper, commandStopper, commitHook, conflictSuppressor);

            if (dataSource is not null)
            {
                options.UseNpgsql(dataSource);
            }

            if (retryOnFailure)
            {
                options.UseNpgsql(npgsql => npgsql.EnableRetryOnFailure());
            }
        }

        if (pooled)
        {
            services.AddDbContextPool<OutcomeDbContext>(ConfigureDbContext);
        }
        else
        {
            services.AddDbContext<OutcomeDbContext>(ConfigureDbContext);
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

        return new Harness(
            connectionString,
            provider,
            observer,
            saveStopper,
            commandStopper,
            commitHook,
            conflictSuppressor);
    }

    private sealed class Harness(
        string connectionString,
        ServiceProvider provider,
        OutcomeObserver observer,
        SaveStopper saveStopper,
        CommandStopper commandStopper,
        CommitHook commitHook,
        ConflictSuppressor conflictSuppressor)
        : IAsyncDisposable
    {
        private const string CountRowsSql = "SELECT COUNT(*) FROM outbox_messages";

        private readonly string _unenlisted =
            new NpgsqlConnectionStringBuilder(connectionString) { Enlist = false }.ConnectionString;

        public string ConnectionString => connectionString;

        public ServiceProvider Provider => provider;

        public OutcomeObserver Observer => observer;

        public SaveStopper SaveStopper => saveStopper;

        public CommandStopper CommandStopper => commandStopper;

        public CommitHook CommitHook => commitHook;

        public ConflictSuppressor ConflictSuppressor => conflictSuppressor;

        public async Task<Guid> ReadRowIdAsync()
        {
            await using var connection = new NpgsqlConnection(_unenlisted);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand("SELECT id FROM outbox_messages", connection);

            return (Guid)(await command.ExecuteScalarAsync(TestToken))!;
        }

        /// <summary>
        /// Terminates the connection of the context and returns once the server ended its session.
        /// </summary>
        public Task TerminateBackendAsync(DbContext db)
        {
            var processId = ((NpgsqlConnection)db.Database.GetDbConnection()).ProcessID;

            return ExecuteAsync($"SELECT pg_terminate_backend({processId}, 30000)");
        }

        /// <summary>
        /// Terminates the connection that commits an outbox row, while it commits.
        /// </summary>
        public Task TerminateCommitsAsync(bool onlyFirst = false)
            => ExecuteAsync(
                $"""
                CREATE SEQUENCE commit_attempts;
                CREATE FUNCTION terminate_commit() RETURNS trigger AS $$
                BEGIN
                    IF nextval('commit_attempts') = 1 OR NOT {onlyFirst} THEN
                        PERFORM pg_terminate_backend(pg_backend_pid());
                    END IF;
                    RETURN NULL;
                END $$ LANGUAGE plpgsql;
                CREATE CONSTRAINT TRIGGER terminate_at_commit AFTER INSERT ON outbox_messages
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION terminate_commit();
                """);

        public Task TerminateInsertsAsync()
            => ExecuteAsync(
                """
                CREATE FUNCTION terminate_insert() RETURNS trigger AS $$
                BEGIN
                    PERFORM pg_terminate_backend(pg_backend_pid());
                    RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE TRIGGER terminate_before_insert BEFORE INSERT ON outbox_messages
                    FOR EACH ROW EXECUTE FUNCTION terminate_insert();
                """);

        public async Task<long> CountRowsAsync()
        {
            await using var connection = new NpgsqlConnection(_unenlisted);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(CountRowsSql, connection);

            return (long)(await command.ExecuteScalarAsync(TestToken))!;
        }

        /// <summary>
        /// Records every call of the transaction id and status functions in the table calls. The
        /// connection string has to search the public schema first.
        /// </summary>
        public Task RecordTransactionQuestionsAsync()
            => ExecuteAsync(
                """
                CREATE TABLE calls (name text);
                CREATE FUNCTION public.txid_current() RETURNS bigint AS $$
                BEGIN
                    INSERT INTO public.calls VALUES ('id');
                    RETURN pg_catalog.txid_current();
                END $$ LANGUAGE plpgsql;
                CREATE FUNCTION public.txid_status(id bigint) RETURNS text AS $$
                BEGIN
                    INSERT INTO public.calls VALUES ('status');
                    RETURN pg_catalog.txid_status(id);
                END $$ LANGUAGE plpgsql;
                """);

        public async Task<long> CountAsync(string table)
        {
            await using var connection = new NpgsqlConnection(_unenlisted);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand($"SELECT COUNT(*) FROM {table}", connection);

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

        /// <summary>
        /// Holds every insert of an outbox row, or its commit, until the returned connection
        /// releases it. The server can be told to ignore the cancellation of the waiting statement.
        /// </summary>
        public async Task<NpgsqlConnection> BlockInsertsAsync(
            bool ignoresCancellation = false,
            bool atCommit = false)
        {
            const string noticeAndLock =
                $"""
                RAISE NOTICE '{InsertWaitsNotice}';
                PERFORM pg_advisory_xact_lock(42);
                """;
            // The notice is raised inside the block, so every cancellation after it is ignored.
            var wait = ignoresCancellation
                ? $"""
                  LOOP
                      BEGIN
                          {noticeAndLock}
                          EXIT;
                      EXCEPTION WHEN query_canceled THEN NULL;
                      END;
                  END LOOP;
                  """
                : noticeAndLock;
            var trigger = atCommit
                ? """
                  CONSTRAINT TRIGGER wait_at_commit AFTER INSERT ON outbox_messages
                  DEFERRABLE INITIALLY DEFERRED
                  """
                : "TRIGGER wait_before_insert BEFORE INSERT ON outbox_messages";

            await ExecuteAsync(
                $"""
                CREATE FUNCTION wait_for_test() RETURNS trigger AS $$
                BEGIN
                    {wait}
                    RETURN NEW;
                END $$ LANGUAGE plpgsql;
                CREATE {trigger} FOR EACH ROW EXECUTE FUNCTION wait_for_test();
                """);
            var blocker = new NpgsqlConnection(_unenlisted);
            await blocker.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand("SELECT pg_advisory_lock(42)", blocker);
            await command.ExecuteNonQueryAsync(TestToken);

            return blocker;
        }

        /// <summary>
        /// Releases the held insert and returns once its transaction ended.
        /// </summary>
        public static async Task WaitForBlockedInsertAsync(NpgsqlConnection blocker)
        {
            await using var command = new NpgsqlCommand(
                "SELECT pg_advisory_unlock(42); SELECT pg_advisory_lock(42)",
                blocker);
            await command.ExecuteNonQueryAsync(TestToken);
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
        private readonly List<(MessageDeliveryKind Kind, string? Id, Guid? RowId, Exception? Exception)>
            _events = [];

        public Action? OnStaged { get; set; }

        public (MessageDeliveryKind Kind, string? Id, Guid? RowId, Exception? Exception)[] Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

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
                _events.Add((
                    delivery.Kind,
                    delivery.Envelope?.MessageId,
                    delivery.OutboxRowId,
                    delivery.Exception));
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

        /// <summary>
        /// Gets or sets what runs once while the next save starts.
        /// </summary>
        public Func<ValueTask>? OnSaving { get; set; }

        public override InterceptionResult<int> SavingChanges(
            DbContextEventData eventData,
            InterceptionResult<int> result)
        {
            RunOnSavingAsync().AsTask().GetAwaiter().GetResult();

            return result;
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (IsStopping)
            {
                throw new InvalidOperationException("save stopped");
            }

            await RunOnSavingAsync();

            return result;
        }

        private ValueTask RunOnSavingAsync()
        {
            var onSaving = OnSaving;
            OnSaving = null;

            return onSaving?.Invoke() ?? default;
        }
    }

    private sealed class CommitHook : DbTransactionInterceptor
    {
        public Func<Task>? OnCommitting { get; set; }

        public override async ValueTask<InterceptionResult> TransactionCommittingAsync(
            DbTransaction transaction,
            TransactionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
        {
            if (OnCommitting is { } onCommitting)
            {
                OnCommitting = null;
                await onCommitting();
            }

            return result;
        }
    }

    private sealed class ConflictSuppressor : SaveChangesInterceptor
    {
        public bool IsSuppressing { get; set; }

        public override InterceptionResult ThrowingConcurrencyException(
            ConcurrencyExceptionEventData eventData,
            InterceptionResult result)
            => IsSuppressing ? InterceptionResult.Suppress() : result;

        public override ValueTask<InterceptionResult> ThrowingConcurrencyExceptionAsync(
            ConcurrencyExceptionEventData eventData,
            InterceptionResult result,
            CancellationToken cancellationToken = default)
            => new(ThrowingConcurrencyException(eventData, result));
    }

    private sealed class CommandStopper : DbCommandInterceptor
    {
        public Action? OnExecuted { get; set; }

        public override DbDataReader ReaderExecuted(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result)
        {
            if (OnExecuted is { } onExecuted)
            {
                result.Dispose();
                onExecuted();
            }

            return result;
        }

        public override async ValueTask<DbDataReader> ReaderExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            DbDataReader result,
            CancellationToken cancellationToken = default)
        {
            if (OnExecuted is { } onExecuted)
            {
                // EF Core does not dispose the reader when an interceptor throws.
                await result.DisposeAsync();
                onExecuted();
            }

            return result;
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

    public sealed record PlaceCancelledOrder : ICommand;

    public sealed class CancelledOrderHandler(IMessageBus bus, CancellationTokenSource cancellation)
        : ICommandHandler<PlaceCancelledOrder>
    {
        public async ValueTask HandleAsync(
            PlaceCancelledOrder command,
            CancellationToken cancellationToken)
        {
            await bus.PublishAsync(new OrderPlaced(1), cancellationToken);
            await cancellation.CancelAsync();
            throw new InvalidOperationException("handler failed");
        }
    }

    public sealed class OrderPlacedHandler : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
            => default;
    }
}
