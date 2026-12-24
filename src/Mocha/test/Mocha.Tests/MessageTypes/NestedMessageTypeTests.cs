using System.Buffers;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;

namespace Mocha.Tests;

public sealed class NestedMessageTypeTests
{
    [Fact]
    public async Task AddNestedMessageTypes_Should_RegisterEveryNestedCase_When_ContractIsNestedTwoLevelsDeep()
    {
        // arrange
        await using var provider = CreateProvider(b => b.AddNestedMessageTypes().AddMessage<OrderResult>());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(
            [
                typeof(OrderResult),
                typeof(OrderResult.Error),
                typeof(OrderResult.Error.Conflict),
                typeof(OrderResult.Error.Conflict.Stale),
                typeof(OrderResult.Error.NotFound),
                typeof(OrderResult.Found)
            ],
            GetRegistered<OrderResult>(runtime));
        var stale = runtime.Messages.GetMessageType(typeof(OrderResult.Error.Conflict.Stale))!;
        Assert.True(stale.IsCompleted);
        Assert.Equal(
            [
                typeof(OrderResult.Error.Conflict.Stale),
                typeof(OrderResult.Error.Conflict),
                typeof(OrderResult.Error),
                typeof(OrderResult)
            ],
            stale.EnclosedMessageTypes.Select(t => t.RuntimeType));
    }

    [Fact]
    public async Task Build_Should_NotRegisterNestedCases_When_SwitchIsOff()
    {
        // arrange
        await using var provider = CreateProvider(b => b.AddMessage<OrderResult>());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal([typeof(OrderResult)], GetRegistered<OrderResult>(runtime));
        Assert.Null(runtime.GetMessageType(runtime.Naming.GetMessageIdentity(typeof(OrderResult.Found))));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddNestedMessageTypes_Should_ApplyToResponseContract_When_OnlyTheRequestIsRegistered(
        bool enabled)
    {
        // arrange
        await using var provider = CreateProvider(b =>
        {
            b.AddMessage<FindOrder>();
            if (enabled)
            {
                b.AddNestedMessageTypes();
            }
        });

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.True(runtime.Messages.IsRegistered(typeof(OrderResult)));
        Assert.Equal(enabled, runtime.Messages.IsRegistered(typeof(OrderResult.Found)));
        Assert.Equal(enabled, runtime.Messages.IsRegistered(typeof(OrderResult.Error.NotFound)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AddNestedMessageTypes_Should_ApplyToTypesRegisteredAtRuntime_When_ContractIsFirstUsed(
        bool enabled)
    {
        // arrange
        await using var provider = CreateProvider(b =>
        {
            if (enabled)
            {
                b.AddNestedMessageTypes();
            }
        });
        var runtime = provider.GetMessagingRuntime();
        var registeredAtBuild = runtime.Messages.IsRegistered(typeof(OrderResult));

        // act
        runtime.GetMessageType(typeof(FindOrder));

        // assert
        Assert.False(registeredAtBuild);
        Assert.True(runtime.Messages.IsRegistered(typeof(OrderResult)));
        Assert.Equal(enabled, runtime.Messages.IsRegistered(typeof(OrderResult.Error.NotFound)));
    }

    [Fact]
    public async Task AddNestedMessageTypes_Should_KeepCasesApart_When_TwoContractsUseTheSameCaseName()
    {
        // arrange
        await using var provider = CreateProvider(b => b
            .AddNestedMessageTypes()
            .AddMessage<OrderResult>()
            .AddMessage<InvoiceResult>());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        var order = runtime.Messages.GetMessageType(typeof(OrderResult.Error.NotFound))!;
        var invoice = runtime.Messages.GetMessageType(typeof(InvoiceResult.Error.NotFound))!;
        Assert.NotEqual(order.Identity, invoice.Identity);
        Assert.Same(order, runtime.GetMessageType(order.Identity));
        Assert.Same(invoice, runtime.GetMessageType(invoice.Identity));
        Assert.Equal(
            new InvoiceResult.Error.NotFound("7"),
            RoundTrip(invoice, new InvoiceResult.Error.NotFound("7")));
        Assert.Equal(new OrderResult.Error.NotFound(7), RoundTrip(order, new OrderResult.Error.NotFound(7)));
    }

    [Fact]
    public async Task AddNestedMessageTypes_Should_ConfigureOnce_When_CalledTwice()
    {
        // arrange
        await using var once = CreateProvider(b => b.AddNestedMessageTypes().AddMessage<OrderResult>());
        await using var twice = CreateProvider(b => b
            .AddNestedMessageTypes()
            .AddMessage<OrderResult>()
            .AddNestedMessageTypes());

        // act
        var expected = GetRegistered<OrderResult>(once.GetMessagingRuntime());
        var actual = GetRegistered<OrderResult>(twice.GetMessagingRuntime());

        // assert
        Assert.Equal(6, expected.Length);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public async Task AddNestedMessageTypes_Should_ApplyToTheWholeBus_When_CalledAfterTheContractIsAdded()
    {
        // arrange
        await using var provider = CreateProvider(b => b.AddMessage<OrderResult>().AddNestedMessageTypes());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(6, GetRegistered<OrderResult>(runtime).Length);
    }

    [Fact]
    public async Task AddNestedMessageTypes_Should_SkipNestedTypesThatAreNotCases_When_ContractHasOtherNestedTypes()
    {
        // arrange
        await using var provider = CreateProvider(b => b
            .AddNestedMessageTypes()
            .AddMessage<ShipmentResult>()
            .AddMessage<OpenResult>());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(
            [typeof(ShipmentResult), typeof(ShipmentResult.Shipped)],
            GetRegistered<ShipmentResult>(runtime));
        Assert.Equal([typeof(OpenResult)], GetRegistered<OpenResult>(runtime));
    }

    [Fact]
    public async Task AddNestedMessageTypes_Should_RegisterNestedImplementations_When_ContractIsAnInterface()
    {
        // arrange
        await using var provider = CreateProvider(b => b.AddNestedMessageTypes().AddMessage<IPaymentResult>());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.True(runtime.Messages.IsRegistered(typeof(IPaymentResult.Paid)));
    }

    [Fact]
    public async Task AddNestedMessageTypes_Should_ConfigureTheBus_When_CalledOnTheBusBuilder()
    {
        // arrange
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        builder.ConfigureMessageBus(bus => bus.AddNestedMessageTypes().AddMessage<OrderResult>());
        builder.AddInMemory();
        await using var provider = services.BuildServiceProvider();

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(6, GetRegistered<OrderResult>(runtime).Length);
    }

    [Fact]
    public async Task AddMessage_Should_RegisterNestedCase_When_SwitchIsOff()
    {
        // arrange
        await using var provider = CreateProvider(b => b
            .AddMessage<OrderResult>()
            .AddMessage<OrderResult.Found>()
            .AddMessage<OrderResult.Error.Conflict.Stale>());

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(
            [typeof(OrderResult), typeof(OrderResult.Error.Conflict.Stale), typeof(OrderResult.Found)],
            GetRegistered<OrderResult>(runtime));
        var stale = runtime.Messages.GetMessageType(typeof(OrderResult.Error.Conflict.Stale))!;
        Assert.Same(stale, runtime.GetMessageType(stale.Identity));
        Assert.Equal(
            [typeof(OrderResult.Error.Conflict.Stale), typeof(OrderResult)],
            stale.EnclosedMessageTypes.Select(t => t.RuntimeType));
        Assert.Equal(
            new OrderResult.Error.Conflict.Stale(3),
            RoundTrip(stale, new OrderResult.Error.Conflict.Stale(3)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Build_Should_Throw_When_SwitchIsCombinedWithAotMode(bool switchFirst)
    {
        // arrange
        await using var provider = CreateProvider(b =>
        {
            if (switchFirst)
            {
                b.AddNestedMessageTypes().ModifyOptions(o => o.IsAotCompatible = true);
            }
            else
            {
                b.ModifyOptions(o => o.IsAotCompatible = true).AddNestedMessageTypes();
            }
        });

        // act
        var error = Assert.Throws<InvalidOperationException>(provider.GetRequiredService<IMessagingRuntime>);

        // assert
        Assert.Equal(
            "AddNestedMessageTypes() finds the nested types of an abstract message type by reflection, "
            + "which is not available when IsAotCompatible is true. "
            + "Remove AddNestedMessageTypes() and register each nested message type with AddMessage<T>().",
            error.Message);
    }

    [Fact]
    public async Task AddMessage_Should_RegisterNestedCasesOneByOne_When_AotMode()
    {
        // arrange
        await using var provider = CreateProvider(b => b
            .ModifyOptions(o => o.IsAotCompatible = true)
            .AddJsonTypeInfoResolver(NestedMessageTypeJsonContext.Default)
            .AddMessage<OrderResult>(d => d.Extend().Configuration.EnclosedTypes = [typeof(OrderResult)])
            .AddMessage<OrderResult.Found>(d => d.Extend().Configuration.EnclosedTypes =
                [typeof(OrderResult.Found), typeof(OrderResult)])
            .AddMessage<OrderResult.Error.NotFound>(d => d.Extend().Configuration.EnclosedTypes =
                [typeof(OrderResult.Error.NotFound), typeof(OrderResult)]));

        // act
        var runtime = provider.GetMessagingRuntime();

        // assert
        Assert.Equal(
            [typeof(OrderResult), typeof(OrderResult.Error.NotFound), typeof(OrderResult.Found)],
            GetRegistered<OrderResult>(runtime));
        var notFound = runtime.Messages.GetMessageType(typeof(OrderResult.Error.NotFound))!;
        Assert.Equal(
            [typeof(OrderResult.Error.NotFound), typeof(OrderResult)],
            notFound.EnclosedMessageTypes.Select(t => t.RuntimeType));
        Assert.Equal(new OrderResult.Error.NotFound(5), RoundTrip(notFound, new OrderResult.Error.NotFound(5)));
        var error = Assert.Throws<InvalidOperationException>(
            () => runtime.GetMessageType(typeof(OrderResult.Error.Conflict.Stale)));
        var missingType = typeof(OrderResult.Error.Conflict.Stale);
        Assert.Equal(
            $"Message type '{missingType.FullName}' was not registered at startup. "
            + "Register it via the source generator or AddMessage<T>(). "
            + "Set IsAotCompatible = false to allow runtime type registration.",
            error.Message);
    }

    private static ServiceProvider CreateProvider(Action<IMessageBusHostBuilder> configure)
    {
        var services = new ServiceCollection();
        var builder = services.AddMessageBus();
        configure(builder);
        builder.AddInMemory();
        return services.BuildServiceProvider();
    }

    private static Type[] GetRegistered<TContract>(MessagingRuntime runtime)
        => runtime.Messages.MessageTypes
            .Select(t => t.RuntimeType)
            .Where(t => typeof(TContract).IsAssignableFrom(t))
            .OrderBy(t => t.FullName, StringComparer.Ordinal)
            .ToArray();

    private static object? RoundTrip(MessageType messageType, object message)
    {
        var serializer = messageType.GetSerializer(MessageContentType.Json)!;
        var writer = new ArrayBufferWriter<byte>();
        serializer.Serialize(message, writer);
        return serializer.Deserialize(writer.WrittenMemory);
    }

    public sealed record FindOrder(int Id) : IEventRequest<OrderResult>;

    public abstract record OrderResult
    {
        public sealed record Found(int Id) : OrderResult;

        public abstract record Error : OrderResult
        {
            public sealed record NotFound(int Id) : Error;

            public abstract record Conflict : Error
            {
                public sealed record Stale(int Version) : Conflict;
            }
        }
    }

    public abstract record InvoiceResult
    {
        public abstract record Error : InvoiceResult
        {
            public sealed record NotFound(string Number) : Error;
        }
    }

    public abstract record ShipmentResult
    {
        public sealed record Shipped(string TrackingNumber) : ShipmentResult;

        public sealed record Address(string City);

        public sealed record Delayed<TReason>(TReason Reason) : ShipmentResult;

        internal sealed record Lost : ShipmentResult;
    }

    public record OpenResult
    {
        public sealed record Closed : OpenResult;
    }

    public interface IPaymentResult
    {
        sealed record Paid(decimal Amount) : IPaymentResult;
    }
}

[JsonSerializable(typeof(NestedMessageTypeTests.OrderResult.Found))]
[JsonSerializable(typeof(NestedMessageTypeTests.OrderResult.Error.NotFound))]
internal partial class NestedMessageTypeJsonContext : JsonSerializerContext;
