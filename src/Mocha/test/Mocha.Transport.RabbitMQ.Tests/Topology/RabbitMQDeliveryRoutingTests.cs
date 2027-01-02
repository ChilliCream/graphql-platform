using Microsoft.Extensions.DependencyInjection;
using Mocha.Middlewares;
using Mocha.Transport.RabbitMQ.Tests.Helpers;
using RabbitMQ.Client;

namespace Mocha.Transport.RabbitMQ.Tests.Topology;

public sealed class RabbitMQDeliveryRoutingTests
{
    [Fact]
    public void GetQueues_Should_FollowEveryBinding_When_ExchangeIsFanout()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Fanout, "audit", "billing");
        Bind(topology, "orders", "audit", routingKey: "ignored");
        Bind(topology, "orders", "billing");

        // act
        var queues = Route(topology, "orders", routingKey: "eu");

        // assert
        Assert.Equal(["audit", "billing"], queues);
    }

    [Fact]
    public void GetQueues_Should_FollowTheEqualRoutingKey_When_ExchangeIsDirect()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Direct, "europe", "america", "all");
        Bind(topology, "orders", "europe", routingKey: "eu");
        Bind(topology, "orders", "america", routingKey: "us");
        Bind(topology, "orders", "all", routingKey: "#");

        // act
        var queues = Route(topology, "orders", routingKey: "eu");

        // assert
        Assert.Equal(["europe"], queues);
    }

    [Theory]
    [InlineData("eu.audit", "eu.audit", true)]
    [InlineData("eu.audit", "eu.Audit", false)]
    [InlineData("eu.*", "eu.audit", true)]
    [InlineData("eu.*", "eu", false)]
    [InlineData("eu.*", "eu.audit.late", false)]
    [InlineData("*", "", false)]
    [InlineData("*.*", ".", true)]
    [InlineData("eu.#", "eu", true)]
    [InlineData("eu.#", "eu.audit.late", true)]
    [InlineData("eu.#", "us.audit", false)]
    [InlineData("#", "", true)]
    [InlineData("#.audit", "audit", true)]
    [InlineData("#.audit", "eu.west.audit", true)]
    [InlineData("#.audit", "eu.audit.late", false)]
    [InlineData("eu.#.audit", "eu.audit", true)]
    [InlineData("eu.#.audit", "eu.west.1.audit", true)]
    [InlineData("#.*", "eu", true)]
    [InlineData("#.*", "", false)]
    [InlineData("", "", true)]
    [InlineData("", "eu", false)]
    public void GetQueues_Should_MatchTheWords_When_ExchangeIsTopic(
        string pattern,
        string routingKey,
        bool matches)
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Topic, "audit");
        Bind(topology, "orders", "audit", routingKey: pattern);

        // act
        var queues = Route(topology, "orders", routingKey);

        // assert
        Assert.Equal(matches ? ["audit"] : [], queues);
    }

    [Theory]
    [InlineData(null, "eu", 5, true)]
    [InlineData("all", "eu", 5, true)]
    [InlineData("all", "eu", 6, false)]
    [InlineData("all", "eu", null, false)]
    [InlineData("any", "eu", 6, true)]
    [InlineData("any", "us", 5, true)]
    [InlineData("any", "us", 6, false)]
    public void GetQueues_Should_FollowTheMatchMode_When_ExchangeIsHeaders(
        string? mode,
        string region,
        int? priority,
        bool matches)
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Headers, "audit");
        var arguments = new Dictionary<string, object> { ["region"] = "eu", ["priority"] = 5 };
        if (mode is not null)
        {
            arguments["x-match"] = mode;
        }

        Bind(topology, "orders", "audit", arguments: arguments);
        var headers = new Dictionary<string, object?> { ["region"] = region };
        if (priority is not null)
        {
            headers["priority"] = priority;
        }

        // act
        var queues = Route(topology, "orders", headers: headers);

        // assert
        Assert.Equal(matches ? ["audit"] : [], queues);
    }

    [Theory]
    [InlineData("all", true)]
    [InlineData("all-with-x", false)]
    [InlineData("any", false)]
    [InlineData("any-with-x", true)]
    public void GetQueues_Should_UseXHeadersOnlyWithX_When_ExchangeIsHeaders(
        string mode,
        bool matches)
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Headers, "audit");
        // Without a header outside x-, "all" matches every message and "any" matches none.
        Bind(
            topology,
            "orders",
            "audit",
            arguments: new Dictionary<string, object>
            {
                ["x-match"] = mode,
                ["x-region"] = "eu",
                ["x-tenant"] = "a"
            });

        // act
        var queues = Route(
            topology,
            "orders",
            headers: new Dictionary<string, object?> { ["x-region"] = "eu" });

        // assert
        Assert.Equal(matches ? ["audit"] : [], queues);
    }

    [Theory]
    [MemberData(nameof(EqualHeaderValues))]
    public void GetQueues_Should_Match_When_TheBrokerTakesTheHeaderValuesForEqual(
        object bound,
        object sent)
    {
        // arrange
        var topology = CreateHeaderBinding(bound);

        // act
        var queues = RouteHeader(topology, sent);

        // assert
        Assert.Equal(["audit"], queues);
    }

    [Theory]
    [MemberData(nameof(DifferentHeaderValues))]
    public void GetQueues_Should_NotMatch_When_TheBrokerTakesTheHeaderValuesForDifferent(
        object bound,
        object? sent)
    {
        // arrange
        var topology = CreateHeaderBinding(bound);

        // act
        var queues = RouteHeader(topology, sent);

        // assert
        Assert.Empty(queues);
    }

    public static TheoryData<object, object> EqualHeaderValues()
        => new()
        {
            { 5, 5L },
            { (short)5, 5 },
            { (byte)5, 5u },
            { new AmqpTimestamp(5), 5L },
            { 0.5f, 0.5d },
            { 1.5m, 1.5m },
            { "eu", "eu"u8.ToArray() },
            { "eu"u8.ToArray(), new BinaryTableValue("eu"u8.ToArray()) },
            { new[] { "eu", "us" }, new List<object?> { "eu"u8.ToArray(), "us" } },
            {
                new Dictionary<string, object> { ["region"] = "eu" },
                new Dictionary<string, object?> { ["region"] = "eu" }
            },
            { new List<object>(), new Dictionary<string, object?>() }
        };

    public static TheoryData<object, object?> DifferentHeaderValues()
        => new()
        {
            { "eu", "us" },
            { "eu", null },
            { "true", true },
            { 5, 5d },
            { 5d, 5 },
            { 5, 5m },
            { 1m, 1.0m },
            { 5L, new AmqpTimestamp(5) },
            { new AmqpTimestamp(5), new AmqpTimestamp(5) },
            { new List<object> { 1 }, new List<object?> { 1L } },
            { new List<object> { "eu" }, new List<object?> { "eu", "us" } },
            {
                new Dictionary<string, object> { ["priority"] = 1 },
                new Dictionary<string, object?> { ["priority"] = 1L }
            }
        };

    [Fact]
    public void GetQueues_Should_MatchOnPresence_When_BoundHeaderHasNoValue()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Headers, "audit");
        Bind(
            topology,
            "orders",
            "audit",
            arguments: new Dictionary<string, object> { ["region"] = null! });

        // act
        var present = Route(
            topology,
            "orders",
            headers: new Dictionary<string, object?> { ["region"] = "eu" });
        var absent = Route(topology, "orders", headers: new Dictionary<string, object?>());

        // assert
        Assert.Equal(["audit"], present);
        Assert.Empty(absent);
    }

    [Fact]
    public void GetQueues_Should_FollowExchangeBindings_When_ExchangeForwardsToAnother()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Topic);
        Declare(topology, "europe", RabbitMQExchangeType.Direct, "audit");
        Declare(topology, "america", RabbitMQExchangeType.Fanout, "billing");
        BindExchange(topology, "orders", "europe", routingKey: "eu.#");
        BindExchange(topology, "orders", "america", routingKey: "us.#");
        Bind(topology, "europe", "audit", routingKey: "eu.west");

        // act
        var queues = Route(topology, "orders", routingKey: "eu.west");

        // assert
        Assert.Equal(["audit"], queues);
    }

    [Fact]
    public void GetQueues_Should_NotFollowIncomingBindings_When_ExchangeIsADestination()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Fanout, "audit");
        Declare(topology, "europe", RabbitMQExchangeType.Fanout, "billing");
        BindExchange(topology, "orders", "europe");
        Bind(topology, "orders", "audit");
        Bind(topology, "europe", "billing");

        // act
        var queues = Route(topology, "europe");

        // assert
        Assert.Equal(["billing"], queues);
    }

    [Fact]
    public void GetQueues_Should_VisitEachExchangeOnce_When_BindingsFormACycle()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "first", RabbitMQExchangeType.Fanout, "audit");
        Declare(topology, "second", RabbitMQExchangeType.Fanout, "billing");
        BindExchange(topology, "first", "second");
        BindExchange(topology, "second", "first");
        BindExchange(topology, "first", "first");
        Bind(topology, "first", "audit");
        Bind(topology, "second", "billing");

        // act
        var queues = Route(topology, "first");

        // assert
        Assert.Equal(["audit", "billing"], queues);
    }

    [Fact]
    public void GetQueues_Should_CountAQueueOnce_When_ItIsBoundTwice()
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Topic, "audit");
        Declare(topology, "europe", RabbitMQExchangeType.Fanout);
        Bind(topology, "orders", "audit", routingKey: "eu.*");
        Bind(topology, "orders", "audit", routingKey: "*.west");
        BindExchange(topology, "orders", "europe", routingKey: "eu.#");
        Bind(topology, "europe", "audit");

        // act
        var queues = Route(topology, "orders", routingKey: "eu.west");

        // assert
        Assert.Equal(["audit"], queues);
    }

    [Fact]
    public void GetQueues_Should_ReturnTheQueue_When_DestinationQueueIsNotInTheTopology()
    {
        // arrange
        var topology = CreateTopology();

        // act
        var queues = Route(topology, exchange: "", routingKey: "response-abc");

        // assert
        Assert.Equal(["response-abc"], queues);
    }

    [Fact]
    public void GetQueues_Should_ReturnNoQueue_When_ExchangeIsNotInTheTopology()
    {
        // arrange
        var topology = CreateTopology();

        // act
        var queues = Route(topology, "orders");

        // assert
        Assert.Empty(queues);
    }

    [Theory]
    [InlineData("CC")]
    [InlineData("BCC")]
    public void GetQueues_Should_RouteByTheExtraKeys_When_MessageHasASenderSelectedHeader(string header)
    {
        // arrange
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Direct, "europe", "america");
        Bind(topology, "orders", "europe", routingKey: "eu");
        Bind(topology, "orders", "america", routingKey: "us");
        var headers = new Dictionary<string, object?> { [header] = new List<object?> { "us" } };

        // act
        var bound = Route(topology, "orders", "eu", headers);
        var direct = Route(topology, exchange: "", "audit", headers);

        // assert
        Assert.Equal(["europe", "america"], bound);
        Assert.Equal(["audit", "us"], direct);
    }

    [Theory]
    [InlineData("rabbitmq://localhost:5672/e/orders")]
    [InlineData("rabbitmq:///e/orders")]
    [InlineData("rabbitmq:e/orders")]
    [InlineData("exchange:orders")]
    public void GetReceivingQueues_Should_FollowTheBindings_When_DestinationIsAnExchange(
        string destination)
    {
        // arrange
        var transport = CreateTransport();
        var envelope = CreateEnvelope(routingKey: "eu.west");

        // act
        var queues = transport.GetReceivingQueues(new Uri(destination), envelope);

        // assert
        Assert.Equal([new Uri("rabbitmq://localhost:5672/q/audit")], queues);
    }

    [Fact]
    public void GetReceivingQueues_Should_UseTheRoutingKeyOfTheAddress_When_ItHasOne()
    {
        // arrange
        var transport = CreateTransport();
        var destination = new Uri("rabbitmq://localhost:5672/e/orders?routingKey=eu.west");

        // act
        var queues = transport.GetReceivingQueues(destination, CreateEnvelope(routingKey: "us"));

        // assert
        Assert.Equal([new Uri("rabbitmq://localhost:5672/q/audit")], queues);
    }

    [Theory]
    [InlineData("rabbitmq://localhost:5672/q/audit", "rabbitmq://localhost:5672/q/audit")]
    [InlineData("queue:audit", "rabbitmq://localhost:5672/q/audit")]
    [InlineData("queue:elsewhere", null)]
    public void GetReceivingQueues_Should_ReturnTheQueue_When_ItIsInTheTopology(
        string destination,
        string? expected)
    {
        // arrange
        var transport = CreateTransport();

        // act
        var queues = transport.GetReceivingQueues(new Uri(destination), CreateEnvelope());

        // assert
        Assert.Equal(expected is null ? [] : [new Uri(expected)], queues);
    }

    [Theory]
    [InlineData("rabbitmq://localhost:5672/other/e/orders")]
    [InlineData("rabbitmq://elsewhere:5672/e/orders")]
    [InlineData("memory://localhost/e/orders")]
    [InlineData("rabbitmq:///orders")]
    public void GetReceivingQueues_Should_ReturnNoQueue_When_DestinationIsNotOfThisTopology(
        string destination)
    {
        // arrange
        var transport = CreateTransport();

        // act
        var queues = transport.GetReceivingQueues(
            new Uri(destination),
            CreateEnvelope(routingKey: "eu.west"));

        // assert
        Assert.Empty(queues);
    }

    [Fact]
    public void GetReceivingQueues_Should_MatchTheHeadersAsSent_When_ExchangeIsHeaders()
    {
        // arrange
        var transport = CreateTransport();
        var envelope = CreateEnvelope();
        envelope.Headers!.Set("region", "eu");

        // act
        var queues = transport.GetReceivingQueues(new Uri("exchange:by-region"), envelope);

        // assert
        Assert.Equal([new Uri("rabbitmq://localhost:5672/q/audit")], queues);
    }

    private static MessagingTransport CreateTransport()
    {
        var runtime = new ServiceCollection()
            .AddMessageBus()
            .AddRabbitMQ(t =>
            {
                t.ConnectionProvider(_ => new StubConnectionProvider());
                t.DeclareExchange("orders").Type(RabbitMQExchangeType.Topic);
                t.DeclareExchange("by-region").Type(RabbitMQExchangeType.Headers);
                t.DeclareQueue("audit");
                t.DeclareBinding("orders", "audit").RoutingKey("eu.*");
                t.DeclareBinding("by-region", "audit")
                    .WithArgument("region", "eu")
                    .WithArgument("x-message-type", "ignored");
            })
            .BuildRuntime();

        return runtime.Transports.OfType<RabbitMQMessagingTransport>().Single();
    }

    private static MessageEnvelope CreateEnvelope(string? routingKey = null)
    {
        var headers = new Headers();
        if (routingKey is not null)
        {
            headers.Set("x-routing-key", routingKey);
        }

        return new MessageEnvelope { Headers = headers };
    }

    private static RabbitMQMessagingTopology CreateHeaderBinding(object value)
    {
        var topology = CreateTopology();
        Declare(topology, "orders", RabbitMQExchangeType.Headers, "audit");
        Bind(
            topology,
            "orders",
            "audit",
            arguments: new Dictionary<string, object> { ["value"] = value });
        return topology;
    }

    private static IReadOnlyList<string> RouteHeader(
        RabbitMQMessagingTopology topology,
        object? value)
        => Route(topology, "orders", headers: new Dictionary<string, object?> { ["value"] = value });

    private static IReadOnlyList<string> Route(
        RabbitMQMessagingTopology topology,
        string exchange,
        string routingKey = "",
        IDictionary<string, object?>? headers = null)
        => RabbitMQDeliveryRouting.GetQueues(topology, exchange, routingKey, headers);

    private static RabbitMQMessagingTopology CreateTopology()
        => new(
            new RabbitMQMessagingTransport(_ => { }),
            new Uri("rabbitmq://localhost:5672/"),
            new RabbitMQBusDefaults(),
            autoProvision: true);

    private static void Declare(
        RabbitMQMessagingTopology topology,
        string exchange,
        string type,
        params string[] queues)
    {
        topology.AddExchange(new RabbitMQExchangeConfiguration { Name = exchange, Type = type });

        foreach (var queue in queues)
        {
            topology.AddQueue(new RabbitMQQueueConfiguration { Name = queue });
        }
    }

    private static void Bind(
        RabbitMQMessagingTopology topology,
        string source,
        string queue,
        string? routingKey = null,
        IDictionary<string, object>? arguments = null)
        => topology.AddBinding(
            new RabbitMQBindingConfiguration
            {
                Source = source,
                Destination = queue,
                DestinationKind = RabbitMQDestinationKind.Queue,
                RoutingKey = routingKey,
                Arguments = arguments
            });

    private static void BindExchange(
        RabbitMQMessagingTopology topology,
        string source,
        string destination,
        string? routingKey = null)
        => topology.AddBinding(
            new RabbitMQBindingConfiguration
            {
                Source = source,
                Destination = destination,
                DestinationKind = RabbitMQDestinationKind.Exchange,
                RoutingKey = routingKey
            });
}
