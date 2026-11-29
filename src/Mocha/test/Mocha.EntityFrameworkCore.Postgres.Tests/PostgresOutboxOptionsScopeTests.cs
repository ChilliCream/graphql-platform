#if NET9_0_OR_GREATER
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
using Mocha.Outbox;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class PostgresOutboxOptionsScopeTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CommitAsync_Should_SignalOutbox_When_OptionsScopeIsDisposed(bool scopedFactory)
    {
        // arrange
        var connectionString = await CreateDatabaseAsync();
        var signal = new StubOutboxSignal();
        var registration = scopedFactory ? ContextRegistration.ScopedFactory : ContextRegistration.ScopedOptions;
        await using var provider = await CreateOutboxProviderAsync(connectionString, registration, signal);
        await using var db = await CreateContextOutlivingScopeAsync(provider, registration);
        using var outbox = CreateOutbox(provider, db);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        await outbox.PersistAsync(CreateEnvelope(), TestToken);
        var signalsBeforeCommit = signal.SetCallCount;

        // act
        await transaction.CommitAsync(TestToken);

        // assert
        Assert.Equal(1, signal.SetCallCount - signalsBeforeCommit);
    }

    private async Task<string> CreateDatabaseAsync()
    {
        var connectionString = await fixture.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<ScopeDbContext>().UseTestNpgsql(connectionString).Options;
        await using var db = new ScopeDbContext(options);
        await db.Database.EnsureCreatedAsync(TestToken);
        return connectionString;
    }

    private static async Task<ScopeDbContext> CreateContextOutlivingScopeAsync(
        IServiceProvider provider,
        ContextRegistration registration)
    {
        await using var scope = provider.CreateAsyncScope();
        var db = registration == ContextRegistration.ScopedFactory
            ? await scope.ServiceProvider
                .GetRequiredService<IDbContextFactory<ScopeDbContext>>()
                .CreateDbContextAsync(TestToken)
            : new ScopeDbContext(scope.ServiceProvider.GetRequiredService<DbContextOptions<ScopeDbContext>>());
        db.Orders.Add(new Order { Id = 1 });
        await db.SaveChangesAsync(TestToken);
        return db;
    }

    private static Task<ServiceProvider> CreateOutboxProviderAsync(
        string connectionString,
        ContextRegistration registration,
        IOutboxSignal signal)
        => CreateProviderAsync(
            connectionString,
            registration,
            services => services.AddKeyedSingleton<IOutboxSignal>(typeof(ScopeDbContext), signal),
            static ef => ef.UsePostgresOutbox());

    // The outbox gets a signal of its own, so that only the interceptors of the context raise the application's signal.
    private static PostgresMessageOutbox CreateOutbox(IServiceProvider provider, ScopeDbContext db)
    {
        var options = provider
            .GetRequiredService<IOptionsMonitor<PostgresMessageOutboxOptions>>()
            .Get(typeof(ScopeDbContext).FullName);

        return new PostgresMessageOutbox(
            db,
            new StubOutboxSignal(),
            options.Queries.InsertEnvelope,
            requireTransaction: true);
    }

    private static MessageEnvelope CreateEnvelope()
        => new()
        {
            MessageId = Guid.NewGuid().ToString(),
            MessageType = "urn:message:order-placed",
            DestinationAddress = "memory://test/queue",
            SentAt = DateTimeOffset.UtcNow,
            Body = "{\"orderId\":1}"u8.ToArray()
        };

    private static async Task<ServiceProvider> CreateProviderAsync(
        string connectionString,
        ContextRegistration registration,
        Action<IServiceCollection> configureServices,
        Action<IEntityFrameworkCoreBuilder> configureEntityFramework)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<MessageRecorder>();
        configureServices(services);

        if (registration == ContextRegistration.ScopedFactory)
        {
            services.AddDbContextFactory<ScopeDbContext>(
                options => options.UseTestNpgsql(connectionString),
                ServiceLifetime.Scoped);
        }
        else
        {
            services.AddDbContext<ScopeDbContext>(options => options.UseTestNpgsql(connectionString));
        }

        var builder = services.AddMessageBus();
        builder.AddEntityFramework<ScopeDbContext>(configureEntityFramework);
        builder.AddEventHandler<OrderPlacedHandler>();
        builder.AddInMemory();

        var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(TestToken);
        return provider;
    }

    private enum ContextRegistration
    {
        ScopedFactory,
        ScopedOptions
    }

    public sealed class ScopeDbContext(DbContextOptions<ScopeDbContext> options) : DbContext(options)
    {
        public DbSet<Order> Orders => Set<Order>();

        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            modelBuilder.Entity<Order>().ToTable("orders").Property(order => order.Id).ValueGeneratedNever();
        }
    }

    public sealed class Order
    {
        public int Id { get; set; }
    }

    public sealed record OrderPlaced(int OrderId);

    public sealed class MessageRecorder
    {
        public TaskCompletionSource<OrderPlaced> Delivered { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class OrderPlacedHandler(MessageRecorder recorder) : IEventHandler<OrderPlaced>
    {
        public ValueTask HandleAsync(OrderPlaced message, CancellationToken cancellationToken)
        {
            recorder.Delivered.TrySetResult(message);
            return default;
        }
    }
}
#endif
