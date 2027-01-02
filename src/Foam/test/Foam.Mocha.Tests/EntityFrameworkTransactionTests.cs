using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Mocha.EntityFrameworkCore;
using Mocha.Mediator;
using ProjectMessaging;
using static Foam.Flow;

namespace Foam.Mocha.Tests;

public sealed class EntityFrameworkTransactionTests : IDisposable
{
    private readonly SqliteConnection _connection = new("DataSource=:memory:");

    private static CancellationToken CancellationToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_RollBack_When_TheStepReturnsADeclaredErrorAfterSaving(bool registerStepsFirst)
    {
        // arrange
        using var host = await CreateHostAsync(mediator =>
        {
            if (registerStepsFirst)
            {
                mediator.AddContractSteps().UseEntityFrameworkTransactions<TransactionDbContext>();
            }
            else
            {
                mediator.UseEntityFrameworkTransactions<TransactionDbContext>().AddContractSteps();
            }
        });
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem(SaveItem.Outcome.Reject), CancellationToken);

        // assert
        Assert.True(result is SaveItem.Rejected { Id: 1 });
        Assert.Empty(await ReadIdsAsync(host.Services));
    }

    [Fact]
    public async Task SendAsync_Should_Commit_When_TheStepSucceedsAfterSaving()
    {
        // arrange
        using var host = await CreateHostAsync(mediator =>
            mediator.AddContractSteps().UseEntityFrameworkTransactions<TransactionDbContext>()
        );
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem(SaveItem.Outcome.Succeed), CancellationToken);

        // assert
        Assert.Equal(1, result.Value);
        Assert.Equal([1], await ReadIdsAsync(host.Services));
    }

    [Fact]
    public async Task SendAsync_Should_RollBack_When_TheStepThrowsAfterSaving()
    {
        // arrange
        using var host = await CreateHostAsync(mediator =>
            mediator.AddContractSteps().UseEntityFrameworkTransactions<TransactionDbContext>()
        );
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            sender.SendAsync(new SaveItem(SaveItem.Outcome.Throw), CancellationToken).AsTask()
        );

        // assert
        Assert.Equal(SaveItem.ExceptionMessage, exception.Message);
        Assert.Empty(await ReadIdsAsync(host.Services));
    }

    [Fact]
    public async Task SendAsync_Should_RollBack_When_AHandwrittenHandlerReturnsAFailedResultAfterSaving()
    {
        // arrange
        using var host = await CreateHostAsync(mediator =>
        {
            mediator.Services.AddScoped<SaveByHandHandler>();
            mediator
                .AddContractSteps()
                .UseEntityFrameworkTransactions<TransactionDbContext>()
                .ConfigureMediator(builder => builder.AddHandler<SaveByHandHandler>());
        });
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveByHand(), CancellationToken);

        // assert
        Assert.Equal(new SaveItem.Rejected(1), result.Error.Value);
        Assert.Empty(await ReadIdsAsync(host.Services));
    }

    [Fact]
    public async Task SendAsync_Should_RollBack_When_TwoFoamModulesAreRegistered()
    {
        // arrange
        using var host = await CreateHostAsync(mediator =>
        {
            mediator.Services.AddScoped<ProjectStore>();
            mediator.AddContractSteps().AddProjectSteps().UseEntityFrameworkTransactions<TransactionDbContext>();
        });
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem(SaveItem.Outcome.Reject), CancellationToken);

        // assert
        Assert.True(result is SaveItem.Rejected { Id: 1 });
        Assert.Empty(await ReadIdsAsync(host.Services));
    }

    [Fact]
    public async Task SendAsync_Should_ReturnTheDeclaredError_When_TransactionsAreNotRegistered()
    {
        // arrange
        using var host = await CreateHostAsync(mediator => mediator.AddContractSteps());
        await using var scope = host.Services.CreateAsyncScope();
        var sender = scope.ServiceProvider.GetRequiredService<ISender>();

        // act
        var result = await sender.SendAsync(new SaveItem(SaveItem.Outcome.Reject), CancellationToken);

        // assert
        Assert.True(result is SaveItem.Rejected { Id: 1 });
        Assert.Equal([1], await ReadIdsAsync(host.Services));
    }

    public void Dispose() => _connection.Dispose();

    private static async Task<int[]> ReadIdsAsync(IServiceProvider services)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TransactionDbContext>();
        return await db.Items.Select(item => item.Id).ToArrayAsync(CancellationToken);
    }

    private async Task<IHost> CreateHostAsync(Action<IMediatorHostBuilder> configure)
    {
        await _connection.OpenAsync(CancellationToken);
        var builder = Host.CreateApplicationBuilder();
        builder.Services.AddScoped<Probe>();
        builder.Services.AddDbContext<TransactionDbContext>(options => options.UseSqlite(_connection));
        configure(builder.Services.AddMediator());
        var host = builder.Build();
        using var scope = host.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<TransactionDbContext>();
        await db.Database.EnsureCreatedAsync(CancellationToken);
        await host.StartAsync(CancellationToken);
        return host;
    }

    internal sealed record SaveByHand : ICommand<Result<int>>;

    internal sealed class SaveByHandHandler(TransactionDbContext db) : ICommandHandler<SaveByHand, Result<int>>
    {
        public async ValueTask<Result<int>> HandleAsync(SaveByHand command, CancellationToken cancellationToken)
            => Error(new SaveItem.Rejected(await db.SaveItemAsync(cancellationToken)));
    }
}
