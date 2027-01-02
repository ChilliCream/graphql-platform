using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Mediator;

namespace Mocha.EntityFrameworkCore.Tests;

public sealed class EntityFrameworkTransactionFailureCheckTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_RollBackAndReturnTheResponse_When_ACheckReportsAFailure(bool useRetries)
    {
        // arrange
        await using var provider = await CreateProviderAsync(AddFailureCheck, useRetries);
        var state = provider.GetRequiredService<HandlerState>();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem("rejected", false), CancellationToken);

        // assert
        Assert.Equal(new SaveResult(false), result);
        Assert.Equal(1, state.Attempts);
        Assert.Empty(await ReadItemsAsync(provider));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_RollBack_When_AnotherCheckReportsNoFailure(bool registerFailureFirst)
    {
        // arrange
        Func<SaveResult, bool> rejects = static result => !result.Success;
        Func<SaveResult, bool> accepts = static _ => false;
        await using var provider = await CreateProviderAsync(builder => builder
            .AddFailureCheck(registerFailureFirst ? rejects : accepts)
            .AddFailureCheck(registerFailureFirst ? accepts : rejects));
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        await sender.SendAsync(new SaveItem("rejected", false), CancellationToken);

        // assert
        Assert.Empty(await ReadItemsAsync(provider));
    }

    [Fact]
    public async Task SendAsync_Should_Commit_When_NoCheckKnowsTheResponse()
    {
        // arrange
        await using var provider = await CreateProviderAsync(AddFailureCheck);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var unknown = await sender.SendAsync(new SaveItemWithResponse("unknown", 123), CancellationToken);
        var absent = await sender.SendAsync(new SaveItemWithResponse("null", null), CancellationToken);
        await sender.SendAsync(new CreateItemCommand("void"), CancellationToken);

        // assert
        Assert.Equal(123, unknown);
        Assert.Null(absent);
        Assert.Equal(["null", "unknown", "void"], await ReadItemsAsync(provider));
    }

    [Fact]
    public async Task SendAsync_Should_JudgeTheRuntimeType_When_TheResponseIsDeclaredAsObject()
    {
        // arrange
        await using var provider = await CreateProviderAsync(AddFailureCheck);
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();
        var expected = new SaveResult(false);

        // act
        var result = await sender.SendAsync(new SaveItemWithResponse("rejected", expected), CancellationToken);

        // assert
        Assert.Same(expected, result);
        Assert.Empty(await ReadItemsAsync(provider));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_FollowTheFinalResponse_When_AnInnerMiddlewareReplacesIt(bool handlerSuccess)
    {
        // arrange
        var replacement = new SaveResult(!handlerSuccess);
        await using var provider = await CreateProviderAsync(builder => builder
            .AddFailureCheck<SaveResult>(static result => !result.Success)
            .Use(new MediatorMiddlewareConfiguration(
                (_, next) => async context =>
                {
                    await next(context);
                    context.Result = replacement;
                },
                "ReplaceResponse")));
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem("item", handlerSuccess), CancellationToken);

        // assert
        Assert.Same(replacement, result);
        Assert.Equal(replacement.Success ? ["item"] : [], await ReadItemsAsync(provider));
    }

    [Fact]
    public async Task SendAsync_Should_ReturnTheFailure_When_TheCallerCancelledMeanwhile()
    {
        // arrange
        await using var provider = await CreateProviderAsync(AddFailureCheck);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(CancellationToken);
        provider.GetRequiredService<HandlerState>().AfterSave = cancellation.Cancel;
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem("rejected", false), cancellation.Token);

        // assert
        Assert.True(cancellation.IsCancellationRequested);
        Assert.Equal(new SaveResult(false), result);
        Assert.Empty(await ReadItemsAsync(provider));
    }

    [Fact]
    public async Task SendAsync_Should_Commit_When_ARetryAfterAFailureSucceeds()
    {
        // arrange
        var interceptor = new FailFirstRollback();
        await using var provider = await CreateProviderAsync(AddFailureCheck, useRetries: true, interceptor);
        var state = provider.GetRequiredService<HandlerState>();
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveRetriedItem(), CancellationToken);

        // assert
        Assert.Equal(new SaveResult(true), result);
        Assert.Equal(2, state.Attempts);
        Assert.Equal(1, interceptor.Rollbacks);
        Assert.Equal(["attempt 2"], await ReadItemsAsync(provider));
    }

    [Fact]
    public async Task SendAsync_Should_RollBackAndThrow_When_ACheckThrows()
    {
        // arrange
        var expected = new InvalidOperationException("Failure check threw.");
        await using var provider = await CreateProviderAsync(
            builder => builder.AddFailureCheck<SaveResult>(_ => throw expected));
        await using var scope = provider.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => sender.SendAsync(new SaveItem("item", true), CancellationToken).AsTask());

        // assert
        Assert.Same(expected, exception);
        Assert.Empty(await ReadItemsAsync(provider));
    }

    [Fact]
    public async Task SendAsync_Should_Commit_When_OnlyAnotherNamedMediatorHasTheCheck()
    {
        // arrange
        const string rejectingMediator = "rejecting";
        await using var provider = await CreateProviderAsync(builder => AddFailureCheck(
            ConfigureMediator(builder.Services.AddMediator(rejectingMediator))));
        await using var scope = provider.CreateAsyncScope();
        var defaultSender = scope.ServiceProvider.GetRequiredService<ISender>();
        var rejectingSender = scope.ServiceProvider.GetRequiredKeyedService<ISender>(rejectingMediator);

        // act
        await defaultSender.SendAsync(new SaveItem("default", false), CancellationToken);
        await rejectingSender.SendAsync(new SaveItem("named", false), CancellationToken);

        // assert
        Assert.Equal(["default"], await ReadItemsAsync(provider));
    }

    public void Dispose() => _connection.Dispose();

    private async Task<ServiceProvider> CreateProviderAsync(
        Action<IMediatorHostBuilder> configure,
        bool useRetries = false,
        IInterceptor? interceptor = null)
    {
        await _connection.OpenAsync(CancellationToken);
        var services = new ServiceCollection();
        services.AddSingleton<HandlerState>();
        services.AddDbContext<TestDbContext>(options =>
        {
            options.UseSqlite(_connection);
            if (useRetries)
            {
                options.UseSqlite(sqlite => sqlite.ExecutionStrategy(static d => new RetryingStrategy(d)));
            }

            if (interceptor is not null)
            {
                options.AddInterceptors(interceptor);
            }
        });
        services.AddScoped<CreateItemHandler>();
        services.AddScoped<SaveItemHandler>();
        services.AddScoped<SaveItemWithResponseHandler>();
        services.AddScoped<SaveRetriedItemHandler>();
        configure(ConfigureMediator(services.AddMediator()));

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using var scope = provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TestDbContext>();
        await db.Database.EnsureCreatedAsync(CancellationToken);
        return provider;
    }

    private static IMediatorHostBuilder ConfigureMediator(IMediatorHostBuilder builder)
    {
        builder.UseEntityFrameworkTransactions<TestDbContext>().ConfigureMediator(b =>
        {
            b.AddHandler<CreateItemHandler>();
            b.AddHandler<SaveItemHandler>();
            b.AddHandler<SaveItemWithResponseHandler>();
            b.AddHandler<SaveRetriedItemHandler>();
        });
        return builder;
    }

    private static void AddFailureCheck(IMediatorHostBuilder builder)
        => builder.AddFailureCheck<SaveResult>(static result => !result.Success);

    private static async Task<string[]> ReadItemsAsync(IServiceProvider provider)
    {
        await using var scope = provider.CreateAsyncScope();
        return await scope.ServiceProvider.GetRequiredService<TestDbContext>().Items
            .OrderBy(item => item.Name)
            .Select(item => item.Name)
            .ToArrayAsync(CancellationToken);
    }

    public sealed record SaveResult(bool Success);

    public sealed record SaveItem(string Name, bool Success) : ICommand<SaveResult>;

    public sealed record SaveItemWithResponse(string Name, object? Response) : ICommand<object?>;

    public sealed record SaveRetriedItem : ICommand<SaveResult>;

    public sealed class HandlerState
    {
        public int Attempts { get; set; }

        public Action? AfterSave { get; set; }
    }

    public sealed class SaveItemHandler(TestDbContext db, HandlerState state) : ICommandHandler<SaveItem, SaveResult>
    {
        public async ValueTask<SaveResult> HandleAsync(SaveItem command, CancellationToken cancellationToken)
        {
            state.Attempts++;
            db.Items.Add(new TestItem { Name = command.Name });
            await db.SaveChangesAsync(cancellationToken);
            state.AfterSave?.Invoke();
            return new SaveResult(command.Success);
        }
    }

    public sealed class SaveItemWithResponseHandler(TestDbContext db) : ICommandHandler<SaveItemWithResponse, object?>
    {
        public async ValueTask<object?> HandleAsync(SaveItemWithResponse command, CancellationToken cancellationToken)
        {
            db.Items.Add(new TestItem { Name = command.Name });
            await db.SaveChangesAsync(cancellationToken);
            return command.Response;
        }
    }

    public sealed class SaveRetriedItemHandler(TestDbContext db, HandlerState state)
        : ICommandHandler<SaveRetriedItem, SaveResult>
    {
        public async ValueTask<SaveResult> HandleAsync(SaveRetriedItem command, CancellationToken cancellationToken)
        {
            var attempt = ++state.Attempts;
            var name = $"attempt {attempt}";
            await db.Database.ExecuteSqlAsync($"INSERT INTO Items (Name) VALUES ({name})", cancellationToken);
            return new SaveResult(attempt > 1);
        }
    }

    private sealed class RetryingStrategy(ExecutionStrategyDependencies dependencies)
        : ExecutionStrategy(dependencies, maxRetryCount: 1, maxRetryDelay: TimeSpan.Zero)
    {
        protected override bool ShouldRetryOn(Exception exception) => exception is TimeoutException;
    }

    private sealed class FailFirstRollback : DbTransactionInterceptor
    {
        public int Rollbacks { get; private set; }

        public override Task TransactionRolledBackAsync(
            DbTransaction transaction,
            TransactionEndEventData eventData,
            CancellationToken cancellationToken = default)
            => ++Rollbacks == 1 ? throw new TimeoutException("Rollback reported a failure.") : Task.CompletedTask;
    }
}
