using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Transport.Postgres.Tests.Helpers;

namespace Mocha.Transport.Postgres.Tests.Behaviors;

[Collection("Postgres")]
public sealed class NestedSagaReplyTests(PostgresFixture fixture)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Saga_Should_HandleNestedReply_When_TransitionNamesTheNestedCase(bool enabled)
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var sagaStates = new InMemorySagaStateStorage();
        var failure = new ConsumeFailure();
        await using var worker = await StartWorkerAsync(db.ConnectionString, sagaStates);
        await using var host = await StartSagaHostAsync(db.ConnectionString, sagaStates, failure, enabled);
        await using var scope = host.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var outcome = await bus.RequestAsync(new Provision(Accept: true), timeout.Token);

        // assert
        Assert.Equal(new Outcome("created"), outcome);
        Assert.Equal(0, sagaStates.Count);
        Assert.False(failure.Error.Task.IsCompleted);
    }

    [Fact]
    public async Task Saga_Should_HandleNestedReplyWithOnAnyReply_When_HostAddsNestedMessageTypes()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var sagaStates = new InMemorySagaStateStorage();
        var failure = new ConsumeFailure();
        await using var worker = await StartWorkerAsync(db.ConnectionString, sagaStates);
        await using var host = await StartSagaHostAsync(db.ConnectionString, sagaStates, failure, enabled: true);
        await using var scope = host.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var outcome = await bus.RequestAsync(new Provision(Accept: false), timeout.Token);

        // assert
        Assert.Equal(new Outcome("rejected"), outcome);
        Assert.Equal(0, sagaStates.Count);
        Assert.False(failure.Error.Task.IsCompleted);
    }

    [Fact]
    public async Task Saga_Should_FailToReadNestedReplyWithOnAnyReply_When_HostDoesNotKnowTheNestedCase()
    {
        // arrange
        await using var db = await fixture.CreateDatabaseAsync();
        var ct = TestContext.Current.CancellationToken;
        var sagaStates = new InMemorySagaStateStorage();
        var failure = new ConsumeFailure();
        await using var worker = await StartWorkerAsync(db.ConnectionString, sagaStates);
        await using var host = await StartSagaHostAsync(db.ConnectionString, sagaStates, failure, enabled: false);
        await using var scope = host.Provider.CreateAsyncScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();
        var messages = ((MessagingRuntime)host.Provider.GetRequiredService<IMessagingRuntime>()).Messages;
        using var timeout = new CancellationTokenSource(s_timeout);

        // act
        var request = bus.RequestAsync(new Provision(Accept: false), timeout.Token).AsTask();
        var error = await failure.Error.Task.WaitAsync(s_timeout, ct);

        // assert
        Assert.IsType<NotSupportedException>(error);
        Assert.Contains("abstract types is not supported", error.Message);
        Assert.Contains(typeof(AccountResult).FullName!, error.Message);
        Assert.True(messages.IsRegistered(typeof(AccountResult.Created)));
        Assert.False(messages.IsRegistered(typeof(AccountResult.Rejected)));
        Assert.Equal(1, sagaStates.Count);
        Assert.False(request.IsCompleted);

        await timeout.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
    }

    private static Task<TestBus> StartWorkerAsync(string connectionString, InMemorySagaStateStorage sagaStates)
        => StartAsync(connectionString, sagaStates, b => b.AddRequestHandler<CreateAccountHandler>());

    private static Task<TestBus> StartSagaHostAsync(
        string connectionString,
        InMemorySagaStateStorage sagaStates,
        ConsumeFailure failure,
        bool enabled)
        => StartAsync(
            connectionString,
            sagaStates,
            b =>
            {
                b.AddSaga<ProvisionSaga>();
                b.ConfigureMessageBus(h => h.UseConsume(failure.CreateMiddleware()));

                if (enabled)
                {
                    b.AddNestedMessageTypes();
                }
            });

    private static async Task<TestBus> StartAsync(
        string connectionString,
        InMemorySagaStateStorage sagaStates,
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(sagaStates);
        services.AddInMemorySagas();

        var builder = services.AddMessageBus();
        configure(builder);

        return await builder.AddPostgres(t => t.ConnectionString(connectionString)).BuildTestBusAsync();
    }

    public sealed class ConsumeFailure
    {
        public TaskCompletionSource<Exception> Error { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public ConsumerMiddlewareConfiguration CreateMiddleware()
            => new(
                (_, next) => async context =>
                {
                    try
                    {
                        await next(context);
                    }
                    catch (Exception ex)
                    {
                        Error.TrySetResult(ex);
                        throw;
                    }
                },
                "ObserveConsumeFailure");
    }

    public sealed record Provision(bool Accept) : IEventRequest<Outcome>;

    public sealed record Outcome(string Value);

    public sealed record CreateAccount(Guid SagaId, bool Accept) : IEventRequest<AccountResult>;

    public abstract record AccountResult
    {
        private AccountResult() { }

        public sealed record Created(Guid SagaId) : AccountResult;

        public sealed record Rejected(Guid SagaId, string Reason) : AccountResult;
    }

    public sealed class ProvisionState : SagaStateBase
    {
        public required bool Accept { get; init; }
    }

    public sealed class ProvisionSaga : Saga<ProvisionState>
    {
        protected override void Configure(ISagaDescriptor<ProvisionState> descriptor)
        {
            descriptor
                .Initially()
                .OnRequest<Provision>()
                .StateFactory(r => new ProvisionState { Accept = r.Accept })
                .Send(s => new CreateAccount(s.Id, s.Accept))
                .TransitionTo("Pending");

            descriptor
                .During("Pending")
                .OnReply<AccountResult.Created>()
                .TransitionTo("Created");

            descriptor
                .During("Pending")
                .OnAnyReply()
                .TransitionTo("Rejected");

            descriptor.Finally("Created").Respond(_ => new Outcome("created"));
            descriptor.Finally("Rejected").Respond(_ => new Outcome("rejected"));
        }
    }

    public sealed class CreateAccountHandler : IEventRequestHandler<CreateAccount, AccountResult>
    {
        public ValueTask<AccountResult> HandleAsync(CreateAccount request, CancellationToken cancellationToken)
        {
            AccountResult result = request.Accept
                ? new AccountResult.Created(request.SagaId)
                : new AccountResult.Rejected(request.SagaId, "rejected");

            return new(result);
        }
    }
}
