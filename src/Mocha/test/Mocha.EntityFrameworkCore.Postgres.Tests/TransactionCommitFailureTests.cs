using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Mediator;
using Mocha.Transport.InMemory;
using Npgsql;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class TransactionCommitFailureTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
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
        await PrepareDatabaseAsync(provider, ct);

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

    [Fact]
    public async Task UseTransaction_Should_PropagateCommitError_When_HandlerReturnsBeforeConstraintFails()
    {
        // arrange
        var ct = TestContext.Current.CancellationToken;
        var connectionString = await fixture.CreateDatabaseAsync();
        var failure = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddDbContext<SeatDbContext>(o => o.UseTestNpgsql(connectionString));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<SeatDbContext>(ef => ef.UseTransaction());
        builder.AddEventHandler<SeatRequestedHandler>();
        builder.ConfigureMessageBus(bus => bus.UseConsume(
            new ConsumerMiddlewareConfiguration(
                (_, next) => async context =>
                {
                    try
                    {
                        await next(context);
                    }
                    catch (Exception ex)
                    {
                        failure.TrySetResult(ex);
                        throw;
                    }
                },
                "CaptureCommitFailure"),
            before: "EntityFrameworkTransaction"));
        builder.AddInMemory();
        await using var provider = services.BuildServiceProvider();
        await PrepareDatabaseAsync(provider, ct);
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(ct);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new SeatRequested(2, "A1"), ct);
        var error = await failure.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);

        // assert
        var commitError = Assert.IsType<PostgresException>(error);
        Assert.Equal(PostgresErrorCodes.UniqueViolation, commitError.SqlState);
        var db = scope.ServiceProvider.GetRequiredService<SeatDbContext>();
        Assert.Equal(1, await db.Reservations.CountAsync(ct));
    }

    private static async Task PrepareDatabaseAsync(IServiceProvider provider, CancellationToken ct)
    {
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
