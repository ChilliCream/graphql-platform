using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Outbox;
using Mocha.Transport.Postgres;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests.Acceptance;

public sealed class TransactionCommitFailureTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Fact]
    public async Task Failed_Should_HoldTheCommitError_When_CommitFailsAfterHandlerReturned()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync(connectionString, ct);

        // act
        await PublishAsync(host, new SeatRequested(2, "A1"), ct);
        await host.Harness.WaitUntilIdleAsync(ct);
        var reservations = await CountReservationsAsync(host, ct);

        // assert
        var published = Assert.Single(host.Harness.Published<SeatRequested>());
        Assert.Empty(host.Harness.Consumed());
        var failed = Assert.Single(host.Harness.Failed<SeatRequested>());
        var commitError = Assert.IsType<PostgresException>(failed.Exception);
        Assert.Equal(
            (1, true, typeof(SeatRequestedHandler), PostgresErrorCodes.UniqueViolation),
            (reservations, published.ViaOutbox, failed.Handler, commitError.SqlState));
    }

    [Fact]
    public async Task Consumed_Should_HoldTheMessage_When_CommitSucceedsAfterHandlerReturned()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        await using var host = await StartAsync(connectionString, ct);

        // act
        await PublishAsync(host, new SeatRequested(2, "B7"), ct);
        await host.Harness.WaitUntilIdleAsync(ct);
        var reservations = await CountReservationsAsync(host, ct);

        // assert
        var published = Assert.Single(host.Harness.Published<SeatRequested>());
        var consumed = Assert.Single(host.Harness.Consumed());
        Assert.Empty(host.Harness.Failed<SeatRequested>());
        Assert.Equal(
            (2, true, typeof(SeatRequestedHandler), new SeatRequested(2, "B7")),
            (reservations, published.ViaOutbox, consumed.Handler, consumed.Message));
    }

    private static Task<AcceptanceHost> StartAsync(string connectionString, CancellationToken ct)
        => AcceptanceHost.StartAsync(
            (services, bus) =>
            {
                services.AddDbContext<SeatDbContext>(o => o.UseTestNpgsql(connectionString));
                bus.AddEntityFramework<SeatDbContext>(ef =>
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

    private static async Task PublishAsync(
        AcceptanceHost host,
        SeatRequested message,
        CancellationToken ct)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SeatDbContext>();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        await bus.PublishAsync(message, ct);
        await transaction.CommitAsync(ct);
    }

    private static async Task<int> CountReservationsAsync(
        AcceptanceHost host,
        CancellationToken ct)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SeatDbContext>();
        return await db.Reservations.CountAsync(ct);
    }

    public sealed record SeatRequested(int Id, string Seat);

    public sealed class SeatRequestedHandler(SeatDbContext db) : IEventHandler<SeatRequested>
    {
        public async ValueTask HandleAsync(SeatRequested message, CancellationToken cancellationToken)
        {
            db.Reservations.Add(new Reservation { Id = message.Id, Seat = message.Seat });
            await db.SaveChangesAsync(cancellationToken);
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
