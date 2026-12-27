using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

/// <summary>
/// Covers a field that reads a value which was not fetched because a type condition of a
/// <c>@require</c> path does not match: the customer c3 has a boss that is a company, so its
/// <c>badge</c> is not fetched, and the order o2 has a company as holder, so its
/// <c>holderPrice</c> is not fetched. Neither is a failure for the fields that read them.
/// </summary>
public sealed class RequireTypeWithheldValueTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_ReturnNullWithoutError_When_LookupKeyIsNotFetchedForUnmatchedTypeCondition()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(Fault.None, changingOrder: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query ($a: Boolean!) {
              orders {
                id
                ... @include(if: $a) {
                  seal
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true });

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReturnNullWithoutError_When_LookupKeyIsSelectedNextToItsReader()
    {
        // arrange
        // The order stays the same, because this operation fetches the orders twice.
        using var gateway = await CreateGatewayAsync(Fault.None, changingOrder: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                customer {
                  id
                  badge
                }
                seal
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData("badgeNote")]
    [InlineData("sealNote")]
    [InlineData("combo")]
    public async Task Require_Should_ReturnNullWithoutError_When_ReaderReadsFieldNotFetchedForUnmatchedType(
        string reader)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(Fault.None, changingOrder: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { id " + reader + " } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: reader);
    }

    [Theory]
    [InlineData("seal", Fault.BadgeFails)]
    [InlineData("sealNote", Fault.BadgeFails)]
    [InlineData("badgeNote", Fault.CustomerIsNotReturned)]
    [InlineData("combo", Fault.HolderPriceFails)]
    public async Task Require_Should_ReportMissingValue_When_ValueOfFirstOrderFailedOrIsNotReturned(
        string reader,
        Fault fault)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(fault, changingOrder: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders { id " + reader + " } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: reader + "_" + fault);
    }

    [Theory]
    [InlineData("seal", Fault.BadgeFails)]
    [InlineData("badgeNote", Fault.CustomerIsNotReturned)]
    public async Task Require_Should_ReportMissingValue_When_ValueOfOnlyOrderFailedOrIsNotReturned(
        string reader,
        Fault fault)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(fault, changingOrder: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest("{ orders(ids: [\"o1\"]) { id " + reader + " } }");

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: reader + "_" + fault);
    }

    [Fact]
    public async Task Require_Should_ReportNonNullViolation_When_NonNullReaderKeyIsNotFetchedForUnmatchedType()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(Fault.None, changingOrder: true);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                sealRequired
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private Task<Gateway> CreateGatewayAsync(Fault fault, bool changingOrder)
    {
        var setup = new Setup(fault, changingOrder);

        return CreateCompositeSchemaAsync(
            [
                (
                    "a",
                    CreateSourceSchema(
                        "a",
                        b => b.AddQueryType<A.Query>(),
                        configureServices: services => services.AddSingleton(setup))),
                (
                    "b",
                    CreateSourceSchema(
                        "b",
                        b => b
                            .AddQueryType<B.Query>()
                            .AddType<B.Customer>()
                            .AddType<B.Company>()
                            .AddType<B.Order>(),
                        configureServices: services => services
                            .AddSingleton(setup)
                            .AddSingleton<B.OrderList>())),
                ("c", CreateSourceSchema("c", b => b.AddQueryType<C.Query>())),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<E.Query>()))
            ],
            enableGlobalObjectIdentification: false);
    }

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    private static int GetNumber(string id) => int.Parse(id[1..]);

    public enum Fault
    {
        None,
        BadgeFails,
        CustomerIsNotReturned,
        HolderPriceFails
    }

    public sealed record Setup(Fault Fault, bool ChangingOrder);

    // a serves the badge of a customer from the id of its boss when that boss is a customer, and
    // the prices of an order from the discount of its customer and of its holder.
    public static class A
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup]
            [Internal]
            public Customer? GetCustomerById([Service] Setup setup, string id)
                => setup.Fault is Fault.CustomerIsNotReturned && id == "c1" ? null : new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public int? GetPrice([Require("customer.discount")] int? discount)
                => GetNumber(Id) * 100 + discount;

            public int? GetHolderPrice([Service] Setup setup, [Require("holder<Customer>.discount")] int? discount)
                => setup.Fault is Fault.HolderPriceFails && Id == "o1"
                    ? throw new GraphQLException("The holder price could not be loaded.")
                    : GetNumber(Id) * 100 + discount;
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int? Discount => GetNumber(Id) * 10;

            [Shareable]
            public string? GetBadge([Service] Setup setup, [Require("boss<Customer>.id")] string? bossId)
                => setup.Fault is Fault.BadgeFails && Id == "c1"
                    ? throw new GraphQLException("The badge could not be loaded.")
                    : "badge" + GetNumber(Id);
        }
    }

    // b lists the orders o1, o2 and o3 in an order that changes with every call. The customer c3 has
    // a company as boss, and the order o2 has a company as holder.
    public static class B
    {
        [InterfaceType("Person")]
        public interface IPerson
        {
            string Id { get; }
        }

        public sealed class Query
        {
            public List<Order> GetOrders([Service] Setup setup, [Service] OrderList orderList, List<string>? ids)
                => [.. orderList.GetNext(setup.ChangingOrder).Where(order => ids is null || ids.Contains(order.Id))];

            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        public sealed class OrderList
        {
            private int _calls;

            public List<Order> GetNext(bool changingOrder)
            {
                List<Order> orders = [new("o2"), new("o3"), new("o1")];
                var rotation = changingOrder ? Interlocked.Increment(ref _calls) % 3 : 0;
                return [.. orders.Skip(rotation), .. orders.Take(rotation)];
            }
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            [Shareable]
            public Customer? GetCustomer() => new("c" + GetNumber(Id));

            public IPerson? GetHolder() => GetNumber(Id) == 2 ? new Company("m2") : new Customer("c" + GetNumber(Id));
        }

        [EntityKey("id")]
        public sealed record Customer(string Id) : IPerson
        {
            public IPerson? GetBoss() => GetNumber(Id) == 3 ? new Company("m3") : new Customer(Id);
        }

        public sealed record Company(string Id) : IPerson;
    }

    // c serves the fields that read the badge, the seal and the holder price of an order.
    public static class C
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public string? GetBadgeNote([Require("customer.badge")] string? badge) => "note " + badge;

            public string? GetSealNote([Require("seal")] string? seal) => "seal note " + seal;

            public int? GetCombo([Require("price")] int? price, [Require("holderPrice")] int? holderPrice)
                => price * 10000 + holderPrice;
        }
    }

    // e finds an order by the badge of its customer and serves its seal.
    public static class E
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderByBadge([Is("customer.badge")] string? badge) => new(new Customer(badge));
        }

        public sealed record Order([property: Shareable] Customer? Customer)
        {
            public string? Seal => "seal " + Customer?.Badge;

            public string SealRequired => "seal " + Customer?.Badge;
        }

        public sealed record Customer([property: Shareable] string? Badge);
    }
}
