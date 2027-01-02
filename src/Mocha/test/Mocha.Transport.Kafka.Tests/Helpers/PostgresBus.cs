using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.EntityFrameworkCore;
using Mocha.Outbox;
using Mocha.Scheduling;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// A started bus with a Kafka transport, a Postgres scheduler, optionally a Postgres outbox, and the hosted
/// services that relay them.
/// </summary>
internal sealed class PostgresBus : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly AsyncServiceScope _scope;
    private readonly IHostedService[] _hostedServices;

    private PostgresBus(ServiceProvider provider)
    {
        _provider = provider;
        _scope = provider.CreateAsyncScope();
        _hostedServices = provider.GetServices<IHostedService>().ToArray();
    }

    public IMessageBus Bus => _scope.ServiceProvider.GetRequiredService<IMessageBus>();

    public OutboxDbContext Db => _scope.ServiceProvider.GetRequiredService<OutboxDbContext>();

    public AsyncServiceScope CreateScope() => _provider.CreateAsyncScope();

    public static async Task<PostgresBus> StartAsync(
        string connectionString,
        string bootstrapServers,
        bool useOutbox,
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<OutboxDbContext>(options => options
            .UseNpgsql(connectionString)
            .ConfigureWarnings(w => w.Ignore(CoreEventId.ManyServiceProvidersCreatedWarning)));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<OutboxDbContext>(ef =>
        {
            ef.UsePostgresScheduling();
            if (useOutbox)
            {
                ef.UsePostgresOutbox();
            }
        });
        configure(builder);
        builder.AddKafka(transport => transport.BootstrapServers(bootstrapServers));

        var provider = services.BuildServiceProvider();
        var bus = new PostgresBus(provider);
        await bus.Db.Database.EnsureCreatedAsync(TestContext.Current.CancellationToken);
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>())
            .StartAsync(TestContext.Current.CancellationToken);

        foreach (var hostedService in bus._hostedServices)
        {
            await hostedService.StartAsync(TestContext.Current.CancellationToken);
        }

        return bus;
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var hostedService in _hostedServices.Reverse())
        {
            await hostedService.StopAsync(CancellationToken.None);
        }

        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
    }

    public sealed class OutboxDbContext(DbContextOptions<OutboxDbContext> options) : DbContext(options)
    {
        protected override void OnModelCreating(ModelBuilder modelBuilder)
        {
            modelBuilder.AddPostgresOutbox();
            modelBuilder.AddPostgresScheduledMessages();
        }
    }
}
