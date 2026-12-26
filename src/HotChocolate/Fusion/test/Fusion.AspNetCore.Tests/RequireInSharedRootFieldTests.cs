using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireInSharedRootFieldTests : FusionTestBase
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnSealAndPriceOfOtherOrder_When_LookupKeyIsAlsoSelectedByClient(bool include)
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              firstOrder {
                id
                ... @include(if: $a) {
                  customer {
                    id
                    badge
                  }
                  seal
                  holderPrice
                }
              }
              other: firstOrder {
                id
                customer {
                  id
                  badge
                }
                seal
                holderPrice
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = include });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include ? "Included" : "Excluded");
        Assert.Equal(2, orderList.Calls);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnSealOfOtherOrder_When_LookupKeyIsAlsoSelectedByClient(bool include)
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              firstOrder {
                id
                ... @include(if: $a) {
                  customer {
                    id
                    badge
                  }
                  seal
                }
              }
              other: firstOrder {
                id
                customer {
                  id
                  badge
                }
                seal
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = include });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: include ? "Included" : "Excluded");
        Assert.Equal(2, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPriceOfEachOrder_When_CustomerHasAnotherOrderWithAPrice()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                customer {
                  id
                  recentOrder {
                    id
                    price
                  }
                }
                price
                points
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCustomerOfTheOrder_When_OneOfTwoRequirementsHasATypeCondition()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              firstOrder {
                id
                customer {
                  id
                }
                price
                holderPrice
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    [Theory]
    [InlineData("price holderPrice taxedPrice", "price taxedPrice", "TypedPathSecond")]
    [InlineData("holderPrice price taxedPrice", "price taxedPrice", "TypedPathFirst")]
    [InlineData("price taxedPrice holderPrice", "price taxedPrice", "TypedPathLast")]
    [InlineData("holderPrice taxedPrice price", "taxedPrice price", "TypedPathFirstTaxedPriceSecond")]
    public async Task Require_Should_ReturnPricesOfOtherOrder_When_FragmentWithTypedPathIsExcluded(
        string conditionalFields,
        string otherFields,
        string postFix)
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            $$"""
            query($a: Boolean!) {
              firstOrder {
                id
                ... @include(if: $a) {
                  {{conditionalFields}}
                }
              }
              other: firstOrder {
                id
                {{otherFields}}
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: postFix);
        Assert.Equal(2, orderList.Calls);
    }

    [Theory]
    [InlineData(true, "OrderKept")]
    [InlineData(false, "OrderChanged")]
    public async Task Require_Should_ReturnPricesOfOtherOrder_When_FragmentWithTheSameFieldsIsExcluded(
        bool keepsOrder,
        string postFix)
    {
        // arrange
        var orderList = new Shop.OrderList { KeepsOrder = keepsOrder };
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              firstOrder {
                id
                ... @include(if: $a) {
                  price
                  taxedPrice
                }
              }
              other: firstOrder {
                id
                taxedPrice
                price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: postFix);
        Assert.Equal(2, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnPricesOfBothOrders_When_FragmentWithTheSameFieldsIsIncluded()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($a: Boolean!) {
              firstOrder {
                id
                ... @include(if: $a) {
                  price
                  taxedPrice
                }
              }
              other: firstOrder {
                id
                taxedPrice
                price
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(2, orderList.Calls);
    }

    [Theory]
    [InlineData("price @include(if: $a) price @include(if: $b)", "Fields")]
    [InlineData("... @include(if: $a) { price } ... @include(if: $b) { price }", "Fragments")]
    public async Task Require_Should_ReturnPriceOfEachOrder_When_PriceIsSelectedTwiceUnderDifferentConditions(
        string prices,
        string postFix)
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            $$"""
            query($a: Boolean!, $b: Boolean!) {
              orders {
                id
                customer {
                  id
                }
                {{prices}}
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["a"] = true, ["b"] = true });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: postFix);
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnRebateOfEachOrder_When_RequiredFieldHasARequirement()
    {
        // arrange
        var orderList = new Shop.OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<Rebates.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b.AddQueryType<Bonuses.Query>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Taxes.Query>()))
            ],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                customer {
                  id
                }
                rebate
              }
            }
            """);

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(1, orderList.Calls);
    }

    private Task<Gateway> CreateGatewayAsync(Shop.OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<Pricing.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b
                        .AddQueryType<Shop.Query>()
                        .AddType<Shop.Customer>()
                        .AddType<Shop.Company>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("c", CreateSourceSchema("c", b => b.AddQueryType<Taxes.Query>())),
                ("e", CreateSourceSchema("e", b => b.AddQueryType<Seals.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    // The discount of customer cN is N * 10 and its level is N * 3. The prices of order oN start with N.
    public static class Pricing
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public int GetPrice([Require("customer.discount")] int? discount)
                => discount is null ? -1 : (int.Parse(Id[1..]) * 100) + discount.Value;

            public int GetPoints([Require("customer.level")] int? level)
                => level is null ? -1 : (int.Parse(Id[1..]) * 1000) + level.Value;

            public int? GetHolderPrice([Require("holder<Customer>.discount")] int? discount)
                => discount is null ? -1 : (int.Parse(Id[1..]) * 100) + discount.Value;

            public int GetTaxedPrice([Require("customer.tax")] int? tax)
                => tax is null ? -1 : (int.Parse(Id[1..]) * 100) + tax.Value;
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int Discount => int.Parse(Id[1..]) * 10;

            public int Level => int.Parse(Id[1..]) * 3;

            [Shareable]
            public string GetBadge([Require("boss<Customer>.id")] string? bossId) => $"badge{Id[1..]}";

            [Shareable]
            public Order RecentOrder => new($"o{int.Parse(Id[1..]) + 1}");
        }
    }

    // Order oN belongs to customer cN, and company m2 holds order o2.
    // Every call returns o1, o2 and o3 in another order, unless the list keeps its order.
    public static class Shop
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] OrderList orderList) => orderList.GetNext();

            public Order GetFirstOrder([Service] OrderList orderList) => orderList.GetNext()[0];
        }

        public sealed class OrderList
        {
            private int _calls;

            public int Calls => _calls;

            public bool KeepsOrder { get; init; }

            public List<Order> GetNext()
                => (Interlocked.Increment(ref _calls) % 3) switch
                {
                    _ when KeepsOrder => [new("o1"), new("o2"), new("o3")],
                    1 => [new("o1"), new("o2"), new("o3")],
                    2 => [new("o2"), new("o3"), new("o1")],
                    _ => [new("o3"), new("o1"), new("o2")]
                };
        }

        [InterfaceType("Person")]
        public interface IPerson
        {
            string Id { get; }
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            [Shareable]
            public Customer? GetCustomer() => new($"c{Id[1..]}");

            public IPerson? GetHolder() => Id is "o2" ? new Company("m2") : new Customer($"c{Id[1..]}");
        }

        [EntityKey("id")]
        public sealed record Customer(string Id) : IPerson
        {
            [Shareable]
            public Order RecentOrder => new($"o{int.Parse(Id[1..]) + 1}");

            public IPerson? GetBoss() => Id is "c3" ? new Company("m3") : new Customer(Id);
        }

        public sealed record Company(string Id) : IPerson;
    }

    // The tax of customer cN is N * 7.
    public static class Taxes
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int Tax => int.Parse(Id[1..]) * 7;
        }
    }

    // The bonus of customer cN is its tax plus 5.
    public static class Bonuses
    {
        public sealed class Query
        {
            public List<Order> GetOrders([Service] Shop.OrderList orderList)
                => orderList.GetNext().ConvertAll(order => new Order(order.Id));

            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public Customer? GetCustomer() => new($"c{Id[1..]}");
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int GetBonus([Require("tax")] int? tax) => tax is null ? -1 : tax.Value + 5;
        }
    }

    // The rebate of order oN is N * 100 plus the bonus of its customer.
    public static class Rebates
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
            public int GetRebate([Require("customer.bonus")] int? bonus)
                => bonus is null ? -1 : (int.Parse(Id[1..]) * 100) + bonus.Value;
        }
    }

    public static class Seals
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderByBadge([Is("customer.badge")] string badge) => new(new Customer(badge));
        }

        public sealed record Order([property: Shareable] Customer Customer)
        {
            public string Seal => $"seal {Customer.Badge}";
        }

        public sealed record Customer([property: Shareable] string Badge);
    }
}
