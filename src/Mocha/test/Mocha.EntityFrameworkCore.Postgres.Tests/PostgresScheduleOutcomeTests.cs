using System.Transactions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Scheduling;
using Mocha.Transport.InMemory;
using Npgsql;
using IsolationLevel = System.Data.IsolationLevel;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

/// <summary>
/// What the observer learns about a message of the stored scheduler.
/// </summary>
public sealed class PostgresScheduleOutcomeTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private const MessageDeliveryKind Scheduled = MessageDeliveryKind.Scheduled;
    private const MessageDeliveryKind Cancelled = MessageDeliveryKind.ScheduleCancelled;
    private const MessageDeliveryKind Committed = MessageDeliveryKind.ScheduleCommitted;
    private const MessageDeliveryKind RolledBack = MessageDeliveryKind.ScheduleRolledBack;
    private const MessageDeliveryKind Unknown = MessageDeliveryKind.ScheduleOutcomeUnknown;
    private const MessageDeliveryKind Released = MessageDeliveryKind.ScheduleReleased;
    private const MessageDeliveryKind Sending = MessageDeliveryKind.TransportSending;
    private const MessageDeliveryKind Sent = MessageDeliveryKind.TransportSent;
    private const MessageDeliveryKind Relayed = MessageDeliveryKind.ScheduleRelayed;
    private const MessageDeliveryKind RelayFailed = MessageDeliveryKind.ScheduleRelayFailed;

    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_ReportRolledBack_When_TransactionRollsBack()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var token = await ScheduleAsync(bus);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.RollbackAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal(
            [(Scheduled, null), (Cancelled, id), (RolledBack, id)],
            host.Observer.Of(token));
        Assert.Equal([token], await host.ReadTokensAsync());
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_ReportCommitted_When_TransactionCommits()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var token = await ScheduleAsync(bus);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.CancelScheduledMessageAsync(token, TestToken);
        var beforeCommit = host.Observer.Of(token);
        await transaction.CommitAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal([(Scheduled, null), (Cancelled, id)], beforeCommit);
        Assert.Equal(
            [(Scheduled, null), (Cancelled, id), (Committed, id)],
            host.Observer.Of(token));
        Assert.Equal([], await host.ReadTokensAsync());
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportNoOutcome_When_NoTransactionIsActive()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);

        // act
        var kept = await ScheduleAsync(bus);
        var cancelled = await ScheduleAsync(bus);
        await bus.CancelScheduledMessageAsync(cancelled, TestToken);

        // assert
        Assert.Equal([(Scheduled, null)], host.Observer.Of(kept));
        Assert.Equal([(Scheduled, null), (Cancelled, null)], host.Observer.Of(cancelled));
        Assert.Equal([kept], await host.ReadTokensAsync());
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportNoOutcome_When_ContextHasNoExtension()
    {
        // arrange
        await using var host = await StartAsync<ScheduleDbContext>(
            static ef => ef.UsePostgresScheduling(),
            configureServices: static (services, connectionString) => services.AddScoped(
                _ => new ScheduleDbContext(
                    new DbContextOptionsBuilder<ScheduleDbContext>()
                        .UseTestNpgsql(connectionString)
                        .Options)));
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var token = await ScheduleAsync(bus);
        await transaction.RollbackAsync(TestToken);

        // assert
        Assert.Equal([(Scheduled, null)], host.Observer.Of(token));
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportCommitted_When_TransactionCommits()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var token = await ScheduleAsync(bus);
        var beforeCommit = host.Observer.Of(token);
        await transaction.CommitAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal([(Scheduled, id)], beforeCommit);
        Assert.Equal([(Scheduled, id), (Committed, id)], host.Observer.Of(token));
        Assert.Equal([token], await host.ReadTokensAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchedulePublishAsync_Should_ReportRolledBack_When_TransactionDoesNotCommit(
        bool isRolledBack)
    {
        // arrange
        await using var host = await StartAsync();
        string token;
        Guid id;

        // act
        await using (var scope = host.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            var transaction = await db.Database.BeginTransactionAsync(TestToken);
            id = transaction.TransactionId;
            token = await ScheduleAsync(bus);

            if (isRolledBack)
            {
                await transaction.RollbackAsync(TestToken);
            }

            await transaction.DisposeAsync();
        }

        // assert
        Assert.Equal([(Scheduled, id), (RolledBack, id)], host.Observer.Of(token));
        Assert.Equal([], await host.ReadTokensAsync());
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportEachToken_When_RolledBackToSavepoint()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var kept = await ScheduleAsync(bus);
        await transaction.CreateSavepointAsync("a", TestToken);
        var discarded = await ScheduleAsync(bus);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal([(Scheduled, id), (Committed, id)], host.Observer.Of(kept));
        Assert.Equal([(Scheduled, id), (RolledBack, id)], host.Observer.Of(discarded));
        Assert.Equal([kept], await host.ReadTokensAsync());
    }

    [Theory]
    [InlineData(IsolationLevel.ReadCommitted)]
    [InlineData(IsolationLevel.Serializable)]
    public async Task CancelScheduledMessageAsync_Should_LeaveOneRolledBack_When_ScheduledInSameOne(
        IsolationLevel isolationLevel)
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(
            isolationLevel,
            TestToken);

        // act
        var token = await ScheduleAsync(bus);
        await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal(
            [(Scheduled, id), (Cancelled, id), (RolledBack, id)],
            host.Observer.Of(token));
        Assert.Equal([], await host.ReadTokensAsync());
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportCommitted_When_CancelIsRolledBackToSavepoint()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var token = await ScheduleAsync(bus);
        await transaction.CreateSavepointAsync("a", TestToken);
        await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal(
            [(Scheduled, id), (Cancelled, id), (Committed, id)],
            host.Observer.Of(token));
        Assert.Equal([token], await host.ReadTokensAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelScheduledMessageAsync_Should_ReportOneOutcome_When_RolledBackAndRepeated(
        bool commits)
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var token = await ScheduleAsync(bus);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await transaction.CreateSavepointAsync("a", TestToken);
        await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.RollbackToSavepointAsync("a", TestToken);
        await bus.CancelScheduledMessageAsync(token, TestToken);
        var secondInARow = await bus.CancelScheduledMessageAsync(token, TestToken);
        await (commits
            ? transaction.CommitAsync(TestToken)
            : transaction.RollbackAsync(TestToken));

        // assert
        var id = transaction.TransactionId;
        Assert.False(secondInARow);
        Assert.Equal(
            [
                (Scheduled, null),
                (Cancelled, id),
                (Cancelled, id),
                (commits ? Committed : RolledBack, id)
            ],
            host.Observer.Of(token));
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_ReportNothing_When_NoMessageIsStored()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var cancelled = await bus.CancelScheduledMessageAsync(
            ToToken(Guid.CreateVersion7()),
            TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.False(cancelled);
        Assert.Equal([], host.Observer.Kinds);
    }

    [Fact]
    public async Task SchedulePublishAsync_Should_ReportNothing_When_InsertIsRejected()
    {
        // arrange
        await using var host = await StartAsync();
        await host.ExecuteAsync(
            "ALTER TABLE scheduled_messages ADD CONSTRAINT reject_rows CHECK (false)");
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var exception = await Assert.ThrowsAsync<PostgresException>(() => ScheduleAsync(bus));
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal(PostgresErrorCodes.CheckViolation, exception.SqlState);
        Assert.Equal([], host.Observer.Kinds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransactionCommit_Should_ReportRolledBack_When_DatabaseRejectsTheCommit(
        bool isCancellation)
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var existing = isCancellation ? await ScheduleAsync(bus) : null;
        await host.RunAtCommitAsync("RAISE EXCEPTION 'commit rejected';");
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var token = await WriteAsync(bus, existing);

        // act
        await Assert.ThrowsAsync<PostgresException>(() => transaction.CommitAsync(TestToken));

        // assert
        Assert.Equal((RolledBack, transaction.TransactionId), host.Observer.Of(token)[^1]);
        Assert.Equal(1, host.Observer.CountOutcomes(token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransactionCommit_Should_ReportRolledBack_When_TransactionIsAborted(
        bool isCancellation)
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var existing = isCancellation ? await ScheduleAsync(bus) : null;
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var token = await WriteAsync(bus, existing);
        await Assert.ThrowsAsync<PostgresException>(
            () => db.Database.ExecuteSqlRawAsync("SELECT 1 / 0", TestToken));

        // act
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal((RolledBack, transaction.TransactionId), host.Observer.Of(token)[^1]);
        Assert.Equal(1, host.Observer.CountOutcomes(token));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransactionCommit_Should_ReportOutcomeUnknown_When_ConnectionIsLost(
        bool isCancellation)
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var existing = isCancellation ? await ScheduleAsync(bus) : null;
        await host.RunAtCommitAsync("PERFORM pg_terminate_backend(pg_backend_pid());");
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var token = await WriteAsync(bus, existing);

        // act
        var exception = await Assert.ThrowsAnyAsync<Exception>(
            () => transaction.CommitAsync(TestToken));

        // assert
        Assert.Equal((Unknown, transaction.TransactionId), host.Observer.Of(token)[^1]);
        Assert.Same(exception, host.Observer.Events[^1].Exception);
        Assert.Equal(1, host.Observer.CountOutcomes(token));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task TransactionScope_Should_ReportOutcome_When_ItEnds(
        bool isCancellation,
        bool completes)
    {
        // arrange
        await using var host = await StartAsync();
        var existing = isCancellation ? await ScheduleInNewScopeAsync(host) : null;
        string token;
        (MessageDeliveryKind, Guid?)[] beforeEnd;

        // act
        using (var ambient = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var scope = host.Provider.CreateAsyncScope())
            {
                var (_, bus) = Resolve(scope);
                token = await WriteAsync(bus, existing);
            }

            beforeEnd = host.Observer.Of(token);

            if (completes)
            {
                ambient.Complete();
            }
        }

        // assert
        var (kind, id) = beforeEnd[^1];
        Assert.Equal(isCancellation ? Cancelled : Scheduled, kind);
        Assert.NotNull(id);
        Assert.Equal(
            [.. beforeEnd, (completes ? Committed : RolledBack, id)],
            host.Observer.Of(token));
        Assert.Equal(completes != isCancellation, (await host.ReadTokensAsync()).Contains(token));
    }

    [Fact]
    public async Task TransactionScope_Should_RollBackTheRow_When_ContextScheduledBeforeIt()
    {
        // arrange
        await using var host = await StartAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);
        var before = await ScheduleAsync(bus);
        string token;

        // act
        using (new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            token = await ScheduleAsync(bus);
        }

        // assert
        var rows = await host.ReadTokensAsync();
        Assert.Equal(
            [Scheduled, RolledBack],
            host.Observer.Of(token).Select(e => e.Item1));
        Assert.Equal([before], rows);
    }

    [Fact]
    public async Task TransactionScope_Should_LeaveOneRolledBack_When_ScheduleIsCancelledInIt()
    {
        // arrange
        await using var host = await StartAsync();
        string token;

        // act
        using (var ambient = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var scope = host.Provider.CreateAsyncScope())
            {
                var (_, bus) = Resolve(scope);
                token = await ScheduleAsync(bus);
                await bus.CancelScheduledMessageAsync(token, TestToken);
            }

            ambient.Complete();
        }

        // assert
        Assert.Equal(
            [Scheduled, Cancelled, RolledBack],
            host.Observer.Of(token).Select(e => e.Item1));
        Assert.Equal([], await host.ReadTokensAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TransactionScope_Should_LeaveOneRolledBack_When_CancelledByAnotherContext(
        bool completes)
    {
        // arrange
        await using var host = await StartAsync();
        string token;

        // act
        using (var ambient = new TransactionScope(TransactionScopeAsyncFlowOption.Enabled))
        {
            await using (var scope = host.Provider.CreateAsyncScope())
            {
                var (_, bus) = Resolve(scope);
                token = await ScheduleAsync(bus);
            }

            await using (var scope = host.Provider.CreateAsyncScope())
            {
                var (_, bus) = Resolve(scope);
                await bus.CancelScheduledMessageAsync(token, TestToken);
            }

            if (completes)
            {
                ambient.Complete();
            }
        }

        // assert
        Assert.Equal(
            [Scheduled, Cancelled, RolledBack],
            host.Observer.Of(token).Select(e => e.Item1));
        Assert.Equal([], await host.ReadTokensAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ExternalTransaction_Should_ReportOutcome_When_EndedWithoutEntityFramework(
        bool isCancellation,
        bool commits)
    {
        // arrange
        await using var host = await StartAsync();
        var existing = isCancellation ? await ScheduleInNewScopeAsync(host) : null;
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        string token;

        // act
        await using (var scope = host.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            await db.Database.UseTransactionAsync(external, TestToken);
            token = await WriteAsync(bus, existing);
            await (commits
                ? external.CommitAsync(TestToken)
                : external.RollbackAsync(TestToken));
        }

        // assert
        Assert.Equal(commits ? Committed : RolledBack, host.Observer.Of(token)[^1].Item1);
        Assert.Equal(1, host.Observer.CountOutcomes(token));
    }

    [Fact]
    public async Task ExternalTransaction_Should_LeaveOneRolledBack_When_ScheduleIsCancelledInIt()
    {
        // arrange
        await using var host = await StartAsync();
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        string token;

        // act
        await using (var scope = host.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            await db.Database.UseTransactionAsync(external, TestToken);
            token = await ScheduleAsync(bus);
            await bus.CancelScheduledMessageAsync(token, TestToken);
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal(
            [Scheduled, Cancelled, RolledBack],
            host.Observer.Of(token).Select(e => e.Item1));
    }

    [Fact]
    public async Task ExternalTransaction_Should_ReportAtOnce_When_CancelIsRolledBackToSavepoint()
    {
        // arrange
        await using var host = await StartAsync();
        var token = await ScheduleInNewScopeAsync(host);
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        MessageDeliveryKind[] afterSavepointRollback;

        // act
        await using (var scope = host.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            var transaction = (await db.Database.UseTransactionAsync(external, TestToken))!;
            await transaction.CreateSavepointAsync("a", TestToken);
            await bus.CancelScheduledMessageAsync(token, TestToken);
            await transaction.RollbackToSavepointAsync("a", TestToken);
            afterSavepointRollback = [.. host.Observer.Of(token).Select(e => e.Item1)];
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal([Scheduled, Cancelled, RolledBack], afterSavepointRollback);
        Assert.Equal(1, host.Observer.CountOutcomes(token));
    }

    [Fact]
    public async Task ExternalTransaction_Should_ReportCommitted_When_EarlierSavepointRestoresRow()
    {
        // arrange
        await using var host = await StartAsync();
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync(TestToken);
        await using var external = await connection.BeginTransactionAsync(TestToken);
        string token;

        // act
        await using (var scope = host.Provider.CreateAsyncScope())
        {
            var (db, bus) = Resolve(scope);
            db.Database.SetDbConnection(connection);
            var transaction = (await db.Database.UseTransactionAsync(external, TestToken))!;
            token = await ScheduleAsync(bus);
            await transaction.CreateSavepointAsync("a", TestToken);
            await bus.CancelScheduledMessageAsync(token, TestToken);
            await transaction.CreateSavepointAsync("b", TestToken);
            await transaction.RollbackToSavepointAsync("b", TestToken);
            await transaction.RollbackToSavepointAsync("a", TestToken);
            await external.CommitAsync(TestToken);
        }

        // assert
        Assert.Equal(
            [Scheduled, Cancelled, Committed],
            host.Observer.Of(token).Select(e => e.Item1));
        Assert.Equal([token], await host.ReadTokensAsync());
    }

    [Fact]
    public async Task CancelScheduledMessageAsync_Should_ReportCommitted_When_TableIsRenamed()
    {
        // arrange
        await using var host = await StartAsync<PostgresSchedulerClockTests.RenamedDbContext>(
            static ef => ef.UsePostgresScheduling());
        await using var scope = host.Provider.CreateAsyncScope();
        var db = scope.ServiceProvider
            .GetRequiredService<PostgresSchedulerClockTests.RenamedDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var existing = await ScheduleAsync(bus);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        var token = await ScheduleAsync(bus);
        await bus.CancelScheduledMessageAsync(existing, TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        var id = transaction.TransactionId;
        Assert.Equal([(Scheduled, id), (Committed, id)], host.Observer.Of(token));
        Assert.Equal(
            [(Scheduled, null), (Cancelled, id), (Committed, id)],
            host.Observer.Of(existing));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchedulePublishAsync_Should_ReportOneOutcome_When_HostHasAnOutboxToo(
        bool outboxFirst)
    {
        // arrange
        await using var host = await StartAsync<TestDbContext>(ef =>
        {
            if (outboxFirst)
            {
                ef.UsePostgresOutbox();
            }

            ef.UsePostgresScheduling();
            ef.UsePostgresOutbox();
        });
        var id = await MessageRows.InsertScheduledAsync(
            host.ConnectionString,
            new MessageEnvelope { MessageId = "1" },
            TestToken);
        var token = ToToken(id);
        await using var scope = host.Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);

        // act
        await bus.PublishAsync(new OrderShipped(1), TestToken);
        await bus.CancelScheduledMessageAsync(token, TestToken);
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal(
            [
                MessageDeliveryKind.OutboxStaged,
                Cancelled,
                MessageDeliveryKind.OutboxCommitted,
                Committed
            ],
            host.Observer.Kinds);
        Assert.Equal(
            [
                "OutboxAtomicSaveInterceptor",
                "OutboxCommitProbeInterceptor",
                "OutboxDbTransactionInterceptor",
                "OutboxSaveChangesInterceptor",
                "SchedulingDbTransactionInterceptor",
                "SchedulingSaveChangesInterceptor"
            ],
            db.GetService<IEnumerable<IInterceptor>>()
                .Select(interceptor => interceptor.GetType().Name)
                .Order(StringComparer.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SchedulePublishAsync_Should_TrackNothing_When_NoObserverIsRegistered(
        bool isAmbient)
    {
        // arrange
        await using var host = await StartAsync(
            observe: false,
            configureConnection: b => b.SearchPath = "public,pg_catalog");
        await host.RecordTransactionQuestionsAsync();
        await using var scope = host.Provider.CreateAsyncScope();
        var (db, bus) = Resolve(scope);
        var state = db.GetService<DbContextOutboxState>();

        // act
        const TransactionScopeAsyncFlowOption flow = TransactionScopeAsyncFlowOption.Enabled;

        using (var ambient = isAmbient ? new TransactionScope(flow) : null)
        {
            await using var transaction = isAmbient
                ? null
                : await db.Database.BeginTransactionAsync(TestToken);
            var token = await ScheduleAsync(bus);
            await bus.CancelScheduledMessageAsync(token, TestToken);
            await (transaction?.CommitAsync(TestToken) ?? Task.CompletedTask);
            ambient?.Complete();
        }

        // assert
        Assert.Null(state.Notifications);
        Assert.Equal(0, await host.CountAsync("calls"));
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayFailedThenRelayed_When_SecondSendSucceeds()
    {
        // arrange
        var dispatch = new ScriptedDispatch(static attempt => attempt.Number == 1
            ? throw new InvalidOperationException("The broker is unreachable.")
            : attempt.SendAsync());
        await using var host = await StartAsync(dispatch: dispatch);
        string token;

        await using (var scope = host.Provider.CreateAsyncScope())
        {
            var (_, bus) = Resolve(scope);
            token = await ScheduleAsync(bus, TimeSpan.Zero);
        }

        // act
        await using (host.StartDispatcher())
        {
            await host.Observer.WaitForAsync(RelayFailed);
        }

        await host.ExecuteAsync(
            "UPDATE scheduled_messages SET leased_until = NOW() - INTERVAL '1 second'");

        await using (host.StartDispatcher())
        {
            await host.Observer.WaitForAsync(Relayed);
        }

        // assert
        var failed = Assert.Single(host.Observer.Events, e => e.Kind == RelayFailed);
        Assert.Equal(
            [
                Scheduled,
                Released, Sending, MessageDeliveryKind.TransportFailed, RelayFailed,
                Released, Sending, Sent, Relayed
            ],
            host.Observer.Kinds);
        Assert.All(
            host.Observer.Events.Where(e => e.Token is not null),
            e => Assert.Equal(token, e.Token));
        Assert.Equal(
            (TimeSpan.FromSeconds(10), "The broker is unreachable."),
            (failed.Delay, failed.Exception?.Message));
        Assert.NotNull(failed.MessageId);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayFailed_When_RowCannotBeRead()
    {
        // arrange
        await using var host = await StartAsync();
        var id = await host.InsertRowAsync("[]");

        // act
        await using (host.StartDispatcher())
        {
            await host.Observer.WaitForAsync(RelayFailed);
        }

        // assert
        var failed = Assert.Single(host.Observer.Events);
        Assert.Equal(
            (RelayFailed, ToToken(id), null, TimeSpan.FromSeconds(10)),
            (failed.Kind, failed.Token, failed.MessageId, failed.Delay));
        Assert.IsType<InvalidOperationException>(failed.Exception);
        Assert.Equal(
            $"Could not deserialize message body for scheduled message with ID {id}. "
            + "The message will be retried.",
            failed.Exception.Message);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportRelayFailed_When_RowHasNoDestination()
    {
        // arrange
        await using var host = await StartAsync();
        var id = await host.InsertRowAsync(
            """{"messageId":"1","destinationAddress":"unknown://nowhere/queue"}""");

        // act
        await using (host.StartDispatcher())
        {
            await host.Observer.WaitForAsync(RelayFailed);
        }

        // assert
        var failed = Assert.Single(host.Observer.Events);
        Assert.Equal(
            (RelayFailed, ToToken(id), "1", TimeSpan.FromSeconds(10)),
            (failed.Kind, failed.Token, failed.MessageId, failed.Delay));
        Assert.IsType<InvalidOperationException>(failed.Exception);
        Assert.Equal(
            "Could not resolve a dispatch endpoint for the destination unknown://nowhere/queue "
            + $"of scheduled message with ID {id}. The message will be retried.",
            failed.Exception.Message);
    }

    [Fact]
    public async Task ProcessAsync_Should_ReportNoRelayOutcome_When_StoppedDuringTheSend()
    {
        // arrange
        var sending = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
        var dispatch = new ScriptedDispatch(async _ =>
        {
            sending.SetResult();
            await Task.Delay(Timeout.Infinite, cancellation.Token);
        });
        await using var host = await StartAsync(dispatch: dispatch);
        await using var scope = host.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);
        var token = await ScheduleAsync(bus, TimeSpan.Zero);
        var processing = host.Provider
            .GetRequiredService<ScheduledMessageDispatcher>()
            .ProcessAsync(cancellation.Token);
        await sending.Task.WaitAsync(s_timeout, TestToken);

        // act
        await cancellation.CancelAsync();
        await processing.WaitAsync(s_timeout, TestToken);

        // assert
        var rows = await host.ReadTokensAsync();
        Assert.Equal(
            [Scheduled, Released, Sending, MessageDeliveryKind.TransportFailed],
            host.Observer.Kinds);
        Assert.Equal([token], rows);
    }

    private static string ToToken(Guid id) => $"postgres-scheduler:{id:D}";

    private static (DbContext Db, IMessageBus Bus) Resolve(AsyncServiceScope scope)
        => (
            scope.ServiceProvider.GetRequiredService<ScheduleDbContext>(),
            scope.ServiceProvider.GetRequiredService<IMessageBus>());

    private static async Task<string> ScheduleAsync(IMessageBus bus, TimeSpan? dueIn = null)
        => (await bus.SchedulePublishAsync(
            new OrderShipped(1),
            DateTimeOffset.UtcNow + (dueIn ?? TimeSpan.FromDays(1)),
            TestToken)).Token!;

    private static async Task<string> ScheduleInNewScopeAsync(Host host)
    {
        await using var scope = host.Provider.CreateAsyncScope();
        var (_, bus) = Resolve(scope);

        return await ScheduleAsync(bus);
    }

    // Cancels the stored message, or schedules one when there is none to cancel.
    private static async Task<string> WriteAsync(IMessageBus bus, string? existing)
    {
        if (existing is null)
        {
            return await ScheduleAsync(bus);
        }

        await bus.CancelScheduledMessageAsync(existing, TestToken);

        return existing;
    }

    private Task<Host> StartAsync(
        bool observe = true,
        ScriptedDispatch? dispatch = null,
        Action<NpgsqlConnectionStringBuilder>? configureConnection = null)
        => StartAsync<ScheduleDbContext>(
            static ef => ef.UsePostgresScheduling(),
            observe,
            dispatch,
            configureConnection);

    private async Task<Host> StartAsync<TContext>(
        Action<IEntityFrameworkCoreBuilder> configure,
        bool observe = true,
        ScriptedDispatch? dispatch = null,
        Action<NpgsqlConnectionStringBuilder>? configureConnection = null,
        Action<IServiceCollection, string>? configureServices = null)
        where TContext : DbContext
    {
        var connectionString = await fixture.CreateDatabaseAsync();

        if (configureConnection is not null)
        {
            var connection = new NpgsqlConnectionStringBuilder(connectionString);
            configureConnection(connection);
            connectionString = connection.ConnectionString;
        }

        var observer = new ScheduleObserver();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<TContext>(o => o.UseTestNpgsql(connectionString));
        configureServices?.Invoke(services, connectionString);

        var builder = services.AddMessageBus();
        builder.AddEntityFramework<TContext>(configure);
        // The transport has no scheduling store of its own here, so Postgres stores the messages.
        var transport = new InMemoryMessagingTransport(t =>
        {
            t.DeclareQueue("shipped");
            t.DispatchEndpoint("shipped").ToQueue("shipped").Publish<OrderShipped>();
        });
        builder.ConfigureMessageBus(b => b.AddTransport(transport));

        if (observe)
        {
            builder.AddDiagnosticEventListener(observer);
        }

        var provider = services.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true });
        var runtime = (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();
        await runtime.StartAsync(TestToken);
        dispatch?.InterceptPublishEndpoint<OrderShipped>(runtime);

        await using (var scope = provider.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<TContext>();
            await db.Database.EnsureCreatedAsync(TestToken);
        }

        return new Host(connectionString, provider, observer);
    }

    public sealed class ScheduleDbContext(DbContextOptions<ScheduleDbContext> options)
        : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresScheduledMessages();
        }
    }

    public sealed record OrderShipped(int OrderId);

    private sealed class Host(
        string connectionString,
        ServiceProvider provider,
        ScheduleObserver observer)
        : IAsyncDisposable
    {
        public string ConnectionString => connectionString;

        public ServiceProvider Provider => provider;

        public ScheduleObserver Observer => observer;

        public async Task ExecuteAsync(string sql)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(sql, connection);
            await command.ExecuteNonQueryAsync(TestToken);
        }

        public async Task<long> CountAsync(string table)
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand($"SELECT COUNT(*) FROM {table}", connection);

            return (long)(await command.ExecuteScalarAsync(TestToken))!;
        }

        public async Task<List<string>> ReadTokensAsync()
        {
            await using var connection = new NpgsqlConnection(connectionString);
            await connection.OpenAsync(TestToken);
            await using var command = new NpgsqlCommand(
                "SELECT id FROM scheduled_messages ORDER BY id",
                connection);
            await using var reader = await command.ExecuteReaderAsync(TestToken);
            var tokens = new List<string>();

            while (await reader.ReadAsync(TestToken))
            {
                tokens.Add(ToToken(reader.GetGuid(0)));
            }

            return tokens;
        }

        /// <summary>
        /// Inserts a due row with the envelope and returns its id.
        /// </summary>
        public async Task<Guid> InsertRowAsync(string envelope)
        {
            var id = Guid.CreateVersion7();
            await ExecuteAsync(
                $"""
                INSERT INTO scheduled_messages
                    (id, envelope, scheduled_time, times_sent, max_attempts, created_at)
                VALUES ('{id}', '{envelope}', NOW(), 0, 10, NOW())
                """);

            return id;
        }

        /// <summary>
        /// Runs the statement while a transaction that wrote a scheduled message commits.
        /// </summary>
        public Task RunAtCommitAsync(string statement)
            => ExecuteAsync(
                $"""
                CREATE FUNCTION run_at_commit() RETURNS trigger AS $$
                BEGIN
                    {statement}
                    RETURN NULL;
                END $$ LANGUAGE plpgsql;
                CREATE CONSTRAINT TRIGGER run_at_commit AFTER INSERT OR DELETE ON scheduled_messages
                    DEFERRABLE INITIALLY DEFERRED FOR EACH ROW EXECUTE FUNCTION run_at_commit();
                """);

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

        public RunningDispatcher StartDispatcher()
        {
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestToken);
            var processing = provider
                .GetRequiredService<ScheduledMessageDispatcher>()
                .ProcessAsync(cancellation.Token);

            return new RunningDispatcher(processing, cancellation);
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    // Stops the dispatcher like a host does and waits until it has returned.
    private sealed class RunningDispatcher(Task processing, CancellationTokenSource cancellation)
        : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            await cancellation.CancelAsync();
            await processing.WaitAsync(s_timeout, TestToken);
            cancellation.Dispose();
        }
    }

    private sealed class ScheduleObserver
        : MessagingDiagnosticEventListener, IMessageDeliveryObserver
    {
        private readonly List<Observed> _events = [];
        private readonly SemaphoreSlim _arrived = new(0);

        public Observed[] Events
        {
            get
            {
                lock (_events)
                {
                    return [.. _events];
                }
            }
        }

        public MessageDeliveryKind[] Kinds => [.. Events.Select(e => e.Kind)];

        public (MessageDeliveryKind, Guid?)[] Of(string token)
            => [.. Events.Where(e => e.Token == token).Select(e => (e.Kind, e.TransactionId))];

        public int CountOutcomes(string token)
            => Of(token).Count(e => e.Item1 is Committed or RolledBack or Unknown);

        public async Task WaitForAsync(MessageDeliveryKind kind)
        {
            while (!Kinds.Contains(kind))
            {
                Assert.True(
                    await _arrived.WaitAsync(s_timeout, TestToken),
                    $"{kind} was not reported.");
            }
        }

        public void OnDelivery(in MessageDeliveryEvent delivery)
        {
            if (delivery.Kind is not (Scheduled or Cancelled or Committed or RolledBack or Unknown
                or Released or Relayed or RelayFailed or Sending or Sent
                or MessageDeliveryKind.TransportFailed
                or MessageDeliveryKind.OutboxStaged
                or MessageDeliveryKind.OutboxCommitted
                or MessageDeliveryKind.OutboxRolledBack))
            {
                return;
            }

            lock (_events)
            {
                _events.Add(new(
                    delivery.Kind,
                    delivery.Token,
                    delivery.TransactionId,
                    delivery.Envelope?.MessageId,
                    delivery.Exception,
                    delivery.Delay));
            }

            _arrived.Release();
        }
    }

    private sealed record Observed(
        MessageDeliveryKind Kind,
        string? Token,
        Guid? TransactionId,
        string? MessageId,
        Exception? Exception,
        TimeSpan? Delay);
}
