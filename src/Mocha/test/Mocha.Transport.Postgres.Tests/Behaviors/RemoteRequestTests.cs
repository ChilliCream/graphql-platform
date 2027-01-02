using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public class RemoteRequestTests(PostgresFixture fixture)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(42)]
    [InlineData(-1)]
    public async Task RequestAsync_Should_ReturnDerivedResponse_When_ClientAddsNestedMessageTypes(int id)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        await using var service = await StartServiceAsync(db.ConnectionString);
        await using var client = await StartClientAsync(db.ConnectionString, b => b.AddNestedMessageTypes());
        await using var scope = client.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var result = await bus.RequestAsync(new FindOrder(id), timeout.Token);

        // assert
        Result expected = id > 0 ? new Result.Found(id) : new Result.Error.Missing(id);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(-1)]
    public async Task RequestAsync_Should_FailToReadDerivedResponse_When_ClientDoesNotKnowTheNestedCase(int id)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        await using var service = await StartServiceAsync(db.ConnectionString);
        await using var client = await StartClientAsync(db.ConnectionString, _ => { });
        await using var scope = client.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var messages = ((MessagingRuntime)client.Provider.GetRequiredService<IMessagingRuntime>()).Messages;
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var error = await Assert.ThrowsAsync<NotSupportedException>(
            () => bus.RequestAsync(new FindOrder(id), timeout.Token).AsTask());

        // assert
        Assert.False(timeout.IsCancellationRequested);
        Assert.Contains("abstract types is not supported", error.Message);
        Assert.Contains(typeof(Result).FullName!, error.Message);
        Assert.True(messages.IsRegistered(typeof(Result)));
        Assert.False(messages.IsRegistered(typeof(Result.Found)));
        Assert.False(messages.IsRegistered(typeof(Result.Error.Missing)));
    }

    [Theory]
    [InlineData(42)]
    [InlineData(-1)]
    public async Task RequestAsync_Should_ReturnDerivedResponse_When_ClientAddsEachNestedCase(int id)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        await using var service = await StartServiceAsync(db.ConnectionString);
        await using var client = await StartClientAsync(
            db.ConnectionString,
            b => b.AddMessage<Result.Found>().AddMessage<Result.Error.Missing>());
        await using var scope = client.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var result = await bus.RequestAsync(new FindOrder(id), timeout.Token);

        // assert
        Result expected = id > 0 ? new Result.Found(id) : new Result.Error.Missing(id);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(42)]
    [InlineData(-1)]
    public async Task RequestAsync_Should_ReturnDerivedResponse_When_AotClientAddsEachNestedCase(int id)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        await using var service = await StartServiceAsync(db.ConnectionString);
        await using var client = await StartClientAsync(
            db.ConnectionString,
            b => b
                .ModifyOptions(o => o.IsAotCompatible = true)
                .AddJsonTypeInfoResolver(RemoteRequestJsonContext.Default)
                .AddMessage<FindOrder>(d => d.Extend().Configuration.EnclosedTypes =
                    [typeof(FindOrder), typeof(IEventRequest<Result>)])
                .AddMessage<Result>(d => d.Extend().Configuration.EnclosedTypes = [typeof(Result)])
                .AddMessage<Result.Found>(d => d.Extend().Configuration.EnclosedTypes =
                    [typeof(Result.Found), typeof(Result)])
                .AddMessage<Result.Error.Missing>(d => d.Extend().Configuration.EnclosedTypes =
                    [typeof(Result.Error.Missing), typeof(Result)]));
        await using var scope = client.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var result = await bus.RequestAsync(new FindOrder(id), timeout.Token);

        // assert
        Result expected = id > 0 ? new Result.Found(id) : new Result.Error.Missing(id);
        Assert.Equal(expected, result);
    }

    [Fact]
    public async Task RequestAsync_Should_ReturnTheCaseOfEachContract_When_TwoContractsUseTheSameCaseName()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        await using var service = await StartServiceAsync(db.ConnectionString);
        await using var client = await StartClientAsync(db.ConnectionString, b => b.AddNestedMessageTypes());
        await using var scope = client.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var order = await bus.RequestAsync(new FindOrder(-1), timeout.Token);
        var invoice = await bus.RequestAsync(new FindInvoice("A-1"), timeout.Token);

        // assert
        Assert.Equal(new Result.Error.Missing(-1), order);
        Assert.Equal(new InvoiceResult.Error.Missing("A-1"), invoice);
    }

    private static Task<TestBus> StartServiceAsync(string connectionString)
        => new ServiceCollection()
            .AddMessageBus()
            .Host(x => x.ServiceName("orders"))
            .AddRequestHandler<FindOrderHandler>()
            .AddRequestHandler<FindInvoiceHandler>()
            .AddPostgres(connectionString)
            .BuildTestBusAsync();

    private static Task<TestBus> StartClientAsync(string connectionString, Action<IMessageBusHostBuilder> configure)
    {
        var builder = new ServiceCollection()
            .AddMessageBus()
            .Host(x => x.ServiceName("client"))
            .RuntimeMode(MessagingRuntimeMode.DispatchOnly)
            .AddPostgres(connectionString);
        configure(builder);
        return builder.BuildTestBusAsync();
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

    public sealed record FindInvoice(string Number) : IEventRequest<InvoiceResult>;

    public abstract record InvoiceResult
    {
        public abstract record Error : InvoiceResult
        {
            public sealed record Missing(string Number) : Error;
        }
    }

    public sealed class FindOrderHandler : IEventRequestHandler<FindOrder, Result>
    {
        public ValueTask<Result> HandleAsync(FindOrder request, CancellationToken cancellationToken)
            => new(request.Id > 0 ? new Result.Found(request.Id) : new Result.Error.Missing(request.Id));
    }

    public sealed class FindInvoiceHandler : IEventRequestHandler<FindInvoice, InvoiceResult>
    {
        public ValueTask<InvoiceResult> HandleAsync(FindInvoice request, CancellationToken cancellationToken)
            => new(new InvoiceResult.Error.Missing(request.Number));
    }
}

[JsonSerializable(typeof(RemoteRequestTests.FindOrder))]
[JsonSerializable(typeof(RemoteRequestTests.Result.Found))]
[JsonSerializable(typeof(RemoteRequestTests.Result.Error.Missing))]
internal partial class RemoteRequestJsonContext : JsonSerializerContext;
