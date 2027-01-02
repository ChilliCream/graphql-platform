using System.Collections.Immutable;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Tests.Streams;

public sealed class StreamTombstoneEnclosedTypeTests
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(typeof(CustomerDeletedHandler), typeof(PartyHandler))]
    [InlineData(typeof(PartyHandler), typeof(CustomerDeletedHandler))]
    public async Task ProcessAsync_Should_RunTheBaseHandler_When_ATombstoneHandlerIsRegistered(
        Type first,
        Type second)
    {
        // arrange
        var recorder = new Recorder();
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream("parties", "billing", Bind(typeof(PartyHandler), typeof(CustomerDeletedHandler))),
            b => Register(b, first, second),
            services => services.AddSingleton(recorder));
        var customer = app.Runtime.GetMessageType(typeof(Customer)).Identity;
        var party = app.Runtime.GetMessageType(typeof(IParty)).Identity;
        var record = app.CreateRecord(new Customer()) with { EnclosedMessageTypes = [customer, party] };

        // act
        await app.Endpoint.RunAsync(record, TestToken);

        // assert
        Assert.True(recorder.Party.Task.IsCompletedSuccessfully);
    }

    [Theory]
    [InlineData(typeof(CustomerDeletedHandler), typeof(PartyHandler))]
    [InlineData(typeof(PartyHandler), typeof(CustomerDeletedHandler))]
    public async Task PublishAsync_Should_ListTheBaseType_When_AStreamTakesTheTombstone(
        Type first,
        Type second)
    {
        // arrange
        ImmutableArray<string>? enclosed = null;
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream("parties", "billing", Bind(typeof(CustomerDeletedHandler))),
            b =>
            {
                Register(b, first, second);
                b.UseDispatch(
                    new DispatchMiddlewareConfiguration(
                        (_, next) => context =>
                        {
                            enclosed = context.Envelope?.EnclosedMessageTypes;
                            return next(context);
                        },
                        "Capture"),
                    after: "Serialization");
                b.AddInMemory();
            },
            services => services.AddSingleton(new Recorder()));
        await using var scope = app.CreateScope();
        var bus = scope.ServiceProvider.GetRequiredService<IMessageBus>();

        // act
        await bus.PublishAsync(new Customer(), TestToken);

        // assert
        Assert.Contains(app.Runtime.GetMessageType(typeof(IParty)).Identity, enclosed!.Value);
    }

    [Theory]
    [InlineData(typeof(CustomerDeletedHandler), typeof(PartyHandler))]
    [InlineData(typeof(PartyHandler), typeof(CustomerDeletedHandler))]
    [InlineData(typeof(CustomerDeletedHandler), typeof(CustomerHandler), typeof(PartyHandler))]
    [InlineData(typeof(CustomerHandler), typeof(CustomerDeletedHandler), typeof(PartyHandler))]
    [InlineData(typeof(Tombstone<Customer>), typeof(PartyHandler))]
    [InlineData(typeof(Tombstone<Customer>), typeof(CustomerHandler), typeof(PartyHandler))]
    public async Task StartAsync_Should_LoseNoEnclosedType_When_ATombstoneIsRegisteredToo(
        params Type[] registrations)
    {
        // arrange
        var withoutTombstone = registrations
            .Where(r => r != typeof(CustomerDeletedHandler) && r != typeof(Tombstone<Customer>))
            .ToArray();

        // act
        var expected = await GetEnclosedIdentitiesAsync(withoutTombstone);
        var actual = await GetEnclosedIdentitiesAsync(registrations);

        // assert
        // A tombstone may add a base type that the order of the ordinary handlers leaves out.
        Assert.Empty(expected.Except(actual));
    }

    [Fact]
    public async Task StartAsync_Should_EncloseALaterType_When_ADefaultTypeIsSet()
    {
        // arrange
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream(
                "parties",
                "billing",
                stream =>
                {
                    Bind(typeof(AuditedHandler))(stream);
                    stream.DefaultMessageType = typeof(Customer);
                }),
            b => b.AddEventHandler<AuditedHandler>(),
            services => services.AddSingleton(new Recorder()),
            b => b.AddInMemory(
                t =>
                {
                    t.BindExplicitly();
                    t.DispatchEndpoint("parties").ToTopic("parties").Publish<IParty>();
                }));

        // act
        var enclosed = app.Runtime.GetMessageType(typeof(Customer)).EnclosedMessageTypes;

        // assert
        Assert.Contains(app.Runtime.GetMessageType(typeof(IParty)), enclosed);
    }

    [Fact]
    public async Task StartAsync_Should_CompleteTheDeletedType_When_ItIsFoundDuringCompletion()
    {
        // arrange
        // The response of the request is discovered while the request is completed.
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream("parties", "billing", Bind(typeof(PartyHandler))),
            b =>
            {
                b.AddEventHandler<PartyHandler>();
                b.AddMessage<Question>(_ => { });
            },
            services => services.AddSingleton(new Recorder()));

        // act
        var late = app.Runtime.Messages.GetMessageType(typeof(Late))!;

        // assert
        Assert.Equal([late.Identity], late.EnclosedMessageIdentities);
    }

    private static async Task<string[]> GetEnclosedIdentitiesAsync(Type[] registrations)
    {
        await using var app = await FakeStreamBus.StartAsync(
            t => t.Stream(
                "parties",
                "billing",
                // The stream needs a handler in the run without a tombstone too.
                Bind([.. registrations.Intersect([typeof(CustomerDeletedHandler)]), typeof(AuditedHandler)])),
            b =>
            {
                Register(b, [.. registrations, typeof(AuditedHandler)]);
                b.AddInMemory();
            },
            services => services.AddSingleton(new Recorder()));

        return [.. app.Runtime.GetMessageType(typeof(Customer)).EnclosedMessageIdentities];
    }

    private static void Register(IMessageBusHostBuilder builder, params Type[] registrations)
    {
        foreach (var registration in registrations)
        {
            if (registration == typeof(CustomerDeletedHandler))
            {
                builder.AddEventHandler<CustomerDeletedHandler>();
            }
            else if (registration == typeof(CustomerHandler))
            {
                builder.AddEventHandler<CustomerHandler>();
            }
            else if (registration == typeof(PartyHandler))
            {
                builder.AddEventHandler<PartyHandler>();
            }
            else if (registration == typeof(AuditedHandler))
            {
                builder.AddEventHandler<AuditedHandler>();
            }
            else
            {
                // As the source generator registers it, before all handlers.
                builder.AddMessage<Tombstone<Customer>>(_ => { });
            }
        }
    }

    private static Action<StreamEndpointConfiguration> Bind(params Type[] handlers)
        => stream =>
        {
            stream.StartFrom = StreamPosition.Earliest;

            foreach (var handler in handlers)
            {
                stream.ConsumerIdentities.Add(handler);
            }
        };

    public interface IParty;

    public interface IAudited;

    public sealed record Customer : IParty, IAudited;

    public sealed record Late;

    public sealed record Question : IEventRequest<Tombstone<Late>>;

    public sealed class Recorder
    {
        public TaskCompletionSource Party { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    public sealed class PartyHandler(Recorder recorder) : IEventHandler<IParty>
    {
        public ValueTask HandleAsync(IParty message, CancellationToken cancellationToken)
        {
            recorder.Party.TrySetResult();
            return default;
        }
    }

    public sealed class CustomerHandler : IEventHandler<Customer>
    {
        public ValueTask HandleAsync(Customer message, CancellationToken cancellationToken) => default;
    }

    public sealed class AuditedHandler : IEventHandler<IAudited>
    {
        public ValueTask HandleAsync(IAudited message, CancellationToken cancellationToken) => default;
    }

    public sealed class CustomerDeletedHandler : IEventHandler<Tombstone<Customer>>
    {
        public ValueTask HandleAsync(Tombstone<Customer> message, CancellationToken cancellationToken)
            => default;
    }
}
