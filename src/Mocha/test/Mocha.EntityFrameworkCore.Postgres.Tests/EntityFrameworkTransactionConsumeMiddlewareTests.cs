using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Transport.InMemory;

namespace Mocha.EntityFrameworkCore.Postgres.Tests;

public sealed class EntityFrameworkTransactionConsumeMiddlewareTests(PostgresFixture fixture)
    : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Fact]
    public async Task UseTransaction_Should_OpenTransactionOnItsOwnContext_When_AnotherContextIsRegisteredLast()
    {
        // arrange
        var firstConnection = await fixture.CreateDatabaseAsync();
        var secondConnection = await fixture.CreateDatabaseAsync();
        var recorder = new TransactionRecorder();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(recorder);
        services.AddDbContext<FirstDbContext>(options => options.UseTestNpgsql(firstConnection));
        services.AddDbContext<SecondDbContext>(options => options.UseTestNpgsql(secondConnection));
        var builder = services.AddMessageBus();
        builder.AddEntityFramework<FirstDbContext>(ef => ef.UseTransaction());
        builder.AddEntityFramework<SecondDbContext>(_ => { });
        builder.AddEventHandler<ContextEventHandler>();
        builder.AddInMemory();
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true });
        await ((MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>()).StartAsync(TestToken);
        await using var scope = provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new ContextEvent(), TestToken);
        var transactions = await recorder.Completed.Task.WaitAsync(TimeSpan.FromSeconds(30), TestToken);

        // assert
        Assert.Equal((true, false), transactions);
    }

    public sealed record ContextEvent;

    public sealed class ContextEventHandler(
        TransactionRecorder recorder,
        FirstDbContext first,
        SecondDbContext second) : IEventHandler<ContextEvent>
    {
        public ValueTask HandleAsync(ContextEvent message, CancellationToken cancellationToken)
        {
            recorder.Completed.TrySetResult((
                first.Database.CurrentTransaction is not null,
                second.Database.CurrentTransaction is not null));

            return default;
        }
    }

    public sealed class TransactionRecorder
    {
        public TaskCompletionSource<(bool First, bool Second)> Completed { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class FirstDbContext(DbContextOptions<FirstDbContext> options) : DbContext(options);

    public sealed class SecondDbContext(DbContextOptions<SecondDbContext> options) : DbContext(options);
}
