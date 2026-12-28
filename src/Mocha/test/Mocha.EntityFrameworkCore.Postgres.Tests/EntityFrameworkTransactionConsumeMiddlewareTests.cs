using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Mocha.EntityFrameworkCore.Postgres.Tests.Helpers;
using Mocha.Middlewares;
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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InvokeAsync_Should_RestoreThePreviousSavepoint_When_NestedMiddlewareExits(bool handlerThrows)
    {
        // arrange
        var connection = await fixture.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddDbContext<FirstDbContext>(options => options.UseTestNpgsql(connection));
        services.AddDbContext<SecondDbContext>(options => options.UseTestNpgsql(connection));
        await using var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var context = new ReceiveContext { Services = scope.ServiceProvider, CancellationToken = TestToken };
        var outer = new EntityFrameworkTransactionConsumeMiddleware(typeof(FirstDbContext), canCheckResponse: true);
        var inner = new EntityFrameworkTransactionConsumeMiddleware(typeof(SecondDbContext), canCheckResponse: true);
        var expected = handlerThrows ? new InvalidOperationException("Handler threw.") : null;
        IConsumerSavepoint? outerSavepoint = null;
        IConsumerSavepoint? innerSavepoint = null;
        IConsumerSavepoint? restoredSavepoint = null;

        // act
        var error = await Record.ExceptionAsync(() => outer.InvokeAsync(context, async consumeContext =>
        {
            outerSavepoint = consumeContext.Features.Get<IConsumerSavepoint>();
            try
            {
                await inner.InvokeAsync(consumeContext, handlerContext =>
                {
                    innerSavepoint = handlerContext.Features.Get<IConsumerSavepoint>();
                    return expected is null ? ValueTask.CompletedTask : ValueTask.FromException(expected);
                });
            }
            finally
            {
                restoredSavepoint = consumeContext.Features.Get<IConsumerSavepoint>();
            }
        }).AsTask());

        // assert
        Assert.Same(expected, error);
        Assert.Equal((true, true), (outerSavepoint is not null, innerSavepoint is not null));
        Assert.NotSame(outerSavepoint, innerSavepoint);
        Assert.Same(outerSavepoint, restoredSavepoint);
        Assert.Null(context.Features.Get<IConsumerSavepoint>());
    }

    [Fact]
    public async Task Push_Should_ReturnTheSharedScopeWithoutChangingTheFeature_When_Disabled()
    {
        // arrange
        var connection = await fixture.CreateDatabaseAsync();
        var options = new DbContextOptionsBuilder<FirstDbContext>().UseTestNpgsql(connection).Options;
        await using var db = new FirstDbContext(options);
        await using var transaction = await db.Database.BeginTransactionAsync(TestToken);
        var context = new ReceiveContext();
        using var outer = EntityFrameworkConsumerSavepoint.Push(context, db, transaction, canCheckResponse: true);
        var revision = context.Features.Revision;
        var otherContext = new ReceiveContext();

        // act
        var scope = EntityFrameworkConsumerSavepoint.Push(context, db, transaction, canCheckResponse: false);
        var otherScope = EntityFrameworkConsumerSavepoint.Push(otherContext, db, transaction, canCheckResponse: false);
        scope.Dispose();
        otherScope.Dispose();

        // assert
        Assert.Same(scope, otherScope);
        Assert.Same(outer, context.Features.Get<IConsumerSavepoint>());
        Assert.Equal(revision, context.Features.Revision);
        Assert.Null(otherContext.Features.Get<IConsumerSavepoint>());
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
