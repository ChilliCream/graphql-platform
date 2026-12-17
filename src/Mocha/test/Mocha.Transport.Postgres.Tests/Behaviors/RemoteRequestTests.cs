using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public class RemoteRequestTests(PostgresFixture fixture)
{
    [Theory]
    [InlineData(42)]
    [InlineData(-1)]
    public async Task RequestAsync_Should_ReturnDerivedResponse_When_OnlyRemoteBusHasHandler(int id)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        await using var service = await new ServiceCollection()
            .AddMessageBus()
            .Host(x => x.ServiceName("orders"))
            .AddRequestHandler<FindOrderHandler>()
            .AddPostgres(db.ConnectionString)
            .BuildTestBusAsync();
        await using var client = await new ServiceCollection()
            .AddMessageBus()
            .Host(x => x.ServiceName("client"))
            .RuntimeMode(MessagingRuntimeMode.DispatchOnly)
            .AddPostgres(db.ConnectionString)
            .BuildTestBusAsync();
        await using var scope = client.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));

        // act
        var result = await bus.RequestAsync(new FindOrder(id), timeout.Token);

        // assert
        Result expected = id > 0 ? new Result.Found(id) : new Result.Error.Missing(id);
        Assert.Equal(expected, result);
    }

    public sealed record FindOrder(int Id) : IEventRequest<Result>;

    public abstract record Result
    {
        public sealed record Found(int Id) : Result;

        public abstract record Error : Result
        {
            public sealed record Missing(int Id) : Error;
        }
    }

    public sealed class FindOrderHandler : IEventRequestHandler<FindOrder, Result>
    {
        public ValueTask<Result> HandleAsync(FindOrder request, CancellationToken cancellationToken)
            => new(request.Id > 0 ? new Result.Found(request.Id) : new Result.Error.Missing(request.Id));
    }
}
