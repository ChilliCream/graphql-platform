using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Mediator;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class MediatorTransactionCommitFailureTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_ThrowTheCommitException_When_CommitFails(bool retryOnFailure)
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddDbContext<SeatDbContext>(
            o => o.UseNpgsql(
                    connectionString,
                    npgsql =>
                    {
                        if (retryOnFailure)
                        {
                            npgsql.EnableRetryOnFailure();
                        }
                    })
                .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)));
        var builder = services.AddMediator().UseEntityFrameworkTransactions<SeatDbContext>();
        services.AddTransient<ReserveSeatHandler>();
        builder.ConfigureMediator(b => b.AddHandler<ReserveSeatHandler>());
        await using var provider = services.BuildServiceProvider();
        await using (var setup = provider.CreateAsyncScope())
        {
            var db = setup.ServiceProvider.GetRequiredService<SeatDbContext>();
            await db.Database.EnsureCreatedAsync(ct);
            await db.Database.ExecuteSqlRawAsync(
                """
                ALTER TABLE reservations
                    ADD CONSTRAINT uq_reservations_seat UNIQUE (seat) DEFERRABLE INITIALLY DEFERRED;
                INSERT INTO reservations (id, seat) VALUES (1, 'A1');
                """,
                ct);
        }

        await using var scope = provider.CreateAsyncScope();
        var mediator = scope.ServiceProvider.GetRequiredService<IMediator>();

        // act
        var error = await Record.ExceptionAsync(() => mediator.SendAsync(new ReserveSeat(2, "A1"), ct).AsTask());

        // assert
        var commitError = Assert.IsType<PostgresException>(error);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, commitError.SqlState);
        await using var check = provider.CreateAsyncScope();
        Assert.Equal(1, await check.ServiceProvider.GetRequiredService<SeatDbContext>().Reservations.CountAsync(ct));
    }

    public sealed record ReserveSeat(int Id, string Seat) : ICommand;

    public sealed class ReserveSeatHandler(SeatDbContext db) : ICommandHandler<ReserveSeat>
    {
        public async ValueTask HandleAsync(ReserveSeat command, CancellationToken cancellationToken)
        {
            db.Reservations.Add(new Reservation { Id = command.Id, Seat = command.Seat });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    public sealed class SeatDbContext(DbContextOptions<SeatDbContext> options) : DbContext(options)
    {
        public DbSet<Reservation> Reservations => Set<Reservation>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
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
