using Microsoft.Extensions.DependencyInjection;
using Mocha.Sagas;
using Mocha.Transport.Nats.Tests.Fixtures;
using Mocha.Transport.Nats.Tests.Helpers;
using NATS.Client.JetStream.Models;

namespace Mocha.Transport.Nats.Tests.Behaviors;

[Collection(JetStreamCollection.Name)]
public sealed class SagaReplyDeliveryTests(JetStreamFixture fixture)
{
    private static readonly TimeSpan s_timeout = TimeSpan.FromSeconds(30);

    [Fact]
    public async Task Saga_Should_CompleteOnAnotherInstance_When_SendingInstanceStopsBeforeReply()
    {
        // arrange
        await using var scope = await fixture.CreateScopeAsync();
        var ct = TestContext.Current.CancellationToken;
        var sagaStates = new InMemorySagaStateStorage();
        var gate = new IdentityUserGate();

        await using var worker = await StartInstanceAsync(
            scope,
            sagaStates,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddRequestHandler<GatedCreateIdentityUserHandler>();
            });
        var instanceA = await StartInstanceAsync(scope, sagaStates, b => b.AddSaga<ProvisionUserSaga>());
        await using var requester = await StartInstanceAsync(scope, sagaStates, _ => { });

        var request = SendProvisionUserAsync(requester, ct);
        await gate.Entered.Task.WaitAsync(s_timeout, ct);
        await using var instanceB = await StartInstanceAsync(scope, sagaStates, b => b.AddSaga<ProvisionUserSaga>());

        // act
        await instanceA.DisposeAsync();
        gate.Release.SetResult();
        var response = await request.WaitAsync(s_timeout, ct);
        await WaitUntilAsync(() => sagaStates.Count == 0, ct);

        // assert
        Assert.Equal("ada@example.com", response.Email);
        Assert.Equal(0, sagaStates.Count);
    }

    [Fact]
    public async Task Saga_Should_ReceiveFaultOnAnotherInstance_When_SendingInstanceStopsBeforeFault()
    {
        // arrange
        await using var scope = await fixture.CreateScopeAsync();
        var ct = TestContext.Current.CancellationToken;
        var sagaStates = new InMemorySagaStateStorage();
        var gate = new IdentityUserGate();

        await using var worker = await StartInstanceAsync(
            scope,
            sagaStates,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddRequestHandler<GatedFailingCreateIdentityUserHandler>();
            });
        var instanceA = await StartInstanceAsync(scope, sagaStates, b => b.AddSaga<ProvisionUserWithFaultSaga>());
        await using var requester = await StartInstanceAsync(scope, sagaStates, _ => { });

        var bus = requester.CreateBus(out var busScope);
        using (busScope)
        {
            await bus.SendAsync(new ProvisionUser("ada@example.com"), ct);
        }

        await gate.Entered.Task.WaitAsync(s_timeout, ct);
        await using var instanceB = await StartInstanceAsync(
            scope,
            sagaStates,
            b => b.AddSaga<ProvisionUserWithFaultSaga>());

        // act
        await instanceA.DisposeAsync();
        gate.Release.SetResult();
        await WaitUntilAsync(() => sagaStates.Count == 0, ct);

        // assert
        Assert.Equal(0, sagaStates.Count);
    }

    [Fact]
    public async Task Saga_Should_ReceiveReply_When_ItsMessagesAreCapturedByAnotherServicesStream()
    {
        // arrange
        await using var scope = await fixture.CreateScopeAsync();
        var ct = TestContext.Current.CancellationToken;
        var sagaStates = new InMemorySagaStateStorage();
        var gate = new IdentityUserGate();
        gate.Release.SetResult();

        await fixture.JetStream.CreateOrUpdateStreamAsync(
            new StreamConfig
            {
                Name = "OTHER_SERVICE",
                Subjects = ["mocha.transport.nats.tests.behaviors.>"],
                Storage = StreamConfigStorage.Memory
            },
            ct);

        await using var instance = await StartInstanceAsync(
            scope,
            sagaStates,
            b =>
            {
                b.Services.AddSingleton(gate);
                b.AddRequestHandler<GatedCreateIdentityUserHandler>();
                b.AddSaga<ProvisionUserSaga>();
            });

        // act
        var response = await SendProvisionUserAsync(instance, ct).WaitAsync(s_timeout, ct);

        // assert
        var consumers = instance.Topology.Consumers;
        Assert.Equal("ada@example.com", response.Email);
        Assert.Equal(
            "OTHER_SERVICE",
            consumers.Single(c => c.Name == "saga-reply-delivery-tests_provision-user").StreamName);
        Assert.Equal(
            NatsNaming.ToStreamName(scope.StreamName),
            consumers.Single(c => c.Name == "mocha_transport_nats_tests_provision-user-saga_reply").StreamName);
    }

    private async Task<TestBus> StartInstanceAsync(
        JetStreamScope scope,
        InMemorySagaStateStorage sagaStates,
        Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        services.AddSingleton(fixture.Connection);
        services.AddSingleton(sagaStates);
        services.AddInMemorySagas();

        var builder = services.AddMessageBus();
        configure(builder);

        return await builder.AddNats(nats => nats.StreamName(scope.StreamName)).BuildTestBusAsync();
    }

    private static Task<UserProvisioned> SendProvisionUserAsync(TestBus requester, CancellationToken ct)
    {
        var bus = requester.CreateBus(out _);
        return bus.RequestAsync(new ProvisionUser("ada@example.com"), ct).AsTask();
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow + s_timeout;

        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(100, ct);
        }
    }

    public sealed record ProvisionUser(string Email) : IEventRequest<UserProvisioned>;

    public sealed record UserProvisioned(Guid SagaId, string Email);

    public sealed record CreateIdentityUser(Guid SagaId, string Email) : IEventRequest<IdentityUserCreated>;

    public sealed record IdentityUserCreated(Guid SagaId);

    public sealed class ProvisionUserState : SagaStateBase
    {
        public required string Email { get; init; }
    }

    public sealed class ProvisionUserSaga : Saga<ProvisionUserState>
    {
        protected override void Configure(ISagaDescriptor<ProvisionUserState> descriptor)
        {
            descriptor
                .Initially()
                .OnRequest<ProvisionUser>()
                .StateFactory(r => new ProvisionUserState { Email = r.Email })
                .Send(s => new CreateIdentityUser(s.Id, s.Email))
                .TransitionTo("IdentityUserPending");

            descriptor
                .During("IdentityUserPending")
                .OnReply<IdentityUserCreated>()
                .TransitionTo("Success");

            descriptor.Finally("Success").Respond(s => new UserProvisioned(s.Id, s.Email));
        }
    }

    public sealed class ProvisionUserWithFaultSaga : Saga<ProvisionUserState>
    {
        protected override void Configure(ISagaDescriptor<ProvisionUserState> descriptor)
        {
            descriptor
                .Initially()
                .OnRequest<ProvisionUser>()
                .StateFactory(r => new ProvisionUserState { Email = r.Email })
                .Send(s => new CreateIdentityUser(s.Id, s.Email))
                .TransitionTo("IdentityUserPending");

            descriptor.During("IdentityUserPending").OnFault().TransitionTo("Failed");

            descriptor.Finally("Failed");
        }
    }

    public sealed class IdentityUserGate
    {
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class GatedCreateIdentityUserHandler(IdentityUserGate gate)
        : IEventRequestHandler<CreateIdentityUser, IdentityUserCreated>
    {
        public async ValueTask<IdentityUserCreated> HandleAsync(
            CreateIdentityUser request,
            CancellationToken cancellationToken)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task.WaitAsync(cancellationToken);
            return new IdentityUserCreated(request.SagaId);
        }
    }

    public sealed class GatedFailingCreateIdentityUserHandler(IdentityUserGate gate)
        : IEventRequestHandler<CreateIdentityUser, IdentityUserCreated>
    {
        public async ValueTask<IdentityUserCreated> HandleAsync(
            CreateIdentityUser request,
            CancellationToken cancellationToken)
        {
            gate.Entered.TrySetResult();
            await gate.Release.Task.WaitAsync(cancellationToken);
            throw new InvalidOperationException("The identity user could not be created.");
        }
    }
}
