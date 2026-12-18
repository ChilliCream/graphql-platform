using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Testing;
using Mocha.Transport.Postgres;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class TransactionCommitFailureTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task WaitForConsumedAsync_Should_ReportFailure_When_CommitFailsAfterHandlerReturned()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var tracker = new MessageTracker();
        var handler = new HandlerProbe();
        await using var host = await StartAsync(connectionString, tracker, handler, ct);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);

        // act
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SeatDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await bus.PublishAsync(new SeatRequested(2, "A1"), ct);
            await transaction.CommitAsync(ct);
        }

        await handler.Returned.Task.WaitAsync(AcceptanceHost.Deadline, ct);
        var error = await Record.ExceptionAsync(
            () => session.WaitForConsumedAsync<SeatRequested, SeatRequestedHandler>(cancellationToken: ct));
        var observed = session.Snapshot();
        var all = tracker.Snapshot();
        int reservations;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            reservations = await scope.ServiceProvider.GetRequiredService<SeatDbContext>()
                .Reservations
                .CountAsync(ct);
        }

        // assert
        Assert.Equal(1, reservations);
        Assert.IsType<MessageTrackingException>(error);
        Assert.Single(observed.Deliveries(MessageDeliveryKind.HandlerSucceeded));
        Assert.Empty(observed.Consumed);
        var failed = Assert.Single(observed.Failed);
        Assert.Equal(typeof(SeatRequestedHandler), failed.ConsumerType);
        var commitError = Assert.IsType<PostgresException>(failed.Error);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, commitError.SqlState);
        Assert.Empty(all.Consumed);
        Assert.Single(all.Failed);
    }

    [Fact]
    public async Task WaitForConsumedAsync_Should_ReturnMessage_When_CommitSucceedsAfterHandlerReturned()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var tracker = new MessageTracker();
        await using var host = await StartAsync(connectionString, tracker, new HandlerProbe(), ct);
        await using var session = tracker.BeginSession(AcceptanceHost.Deadline);

        // act
        await using (var scope = host.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<SeatDbContext>();
            var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            await bus.PublishAsync(new SeatRequested(2, "B7"), ct);
            await transaction.CommitAsync(ct);
        }

        var consumed = await session.WaitForConsumedAsync<SeatRequested, SeatRequestedHandler>(
            cancellationToken: ct);
        var observed = session.Snapshot();
        int reservations;
        await using (var scope = host.Services.CreateAsyncScope())
        {
            reservations = await scope.ServiceProvider.GetRequiredService<SeatDbContext>()
                .Reservations
                .CountAsync(ct);
        }

        // assert
        Assert.Equal(new SeatRequested(2, "B7"), consumed);
        Assert.Equal(2, reservations);
        Assert.Equal(typeof(SeatRequestedHandler), Assert.Single(observed.Consumed).ConsumerType);
        Assert.Empty(observed.Failed);
        Assert.Single(observed.Published<SeatRequested>());
    }

    private static Task<AcceptanceHost> StartAsync(
        string connectionString,
        MessageTracker tracker,
        HandlerProbe handler,
        CancellationToken ct)
        => AcceptanceHost.StartAsync(
            (services, bus) =>
            {
                services.AddSingleton(handler);
                services.AddDbContext<SeatDbContext>(o => o.UseTestNpgsql(connectionString));
                bus.AddMessageTracking(tracker)
                    .AddEntityFramework<SeatDbContext>(ef =>
                    {
                        ef.UseTransaction();
                        ef.UsePostgresOutbox();
                    })
                    .AddEventHandler<SeatRequestedHandler>()
                    .AddPostgres(t => t.ConnectionString(connectionString));
            },
            prepare: async provider =>
            {
                await using var scope = provider.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<SeatDbContext>();
                await db.Database.EnsureCreatedAsync(ct);
                await db.Database.ExecuteSqlRawAsync(
                    """
                    ALTER TABLE reservations
                        ADD CONSTRAINT uq_reservations_seat UNIQUE (seat) DEFERRABLE INITIALLY DEFERRED;
                    INSERT INTO reservations (id, seat) VALUES (1, 'A1');
                    """,
                    ct);
            });

    public sealed record SeatRequested(int Id, string Seat);

    public sealed class HandlerProbe
    {
        public TaskCompletionSource Returned { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class SeatRequestedHandler(SeatDbContext db, HandlerProbe probe) : IEventHandler<SeatRequested>
    {
        public async ValueTask HandleAsync(SeatRequested message, CancellationToken cancellationToken)
        {
            db.Reservations.Add(new Reservation { Id = message.Id, Seat = message.Seat });
            await db.SaveChangesAsync(cancellationToken);
            probe.Returned.TrySetResult();
        }
    }

    public sealed class SeatDbContext(DbContextOptions<SeatDbContext> options) : DbContext(options)
    {
        public DbSet<Reservation> Reservations => Set<Reservation>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            modelBuilder.Entity<Reservation>(e =>
            {
                e.ToTable("reservations");
                e.Property(r => r.Id).HasColumnName("id").ValueGeneratedNever();
                e.Property(r => r.Seat).HasColumnName("seat");
            });
        }
    }

    public sealed class Reservation
    {
        public int Id { get; set; }

        public required string Seat { get; set; }
    }
}
