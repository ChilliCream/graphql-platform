using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireTypedPathNestedEntityTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_NotRequestSeal_When_ItsFragmentIsExcluded()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                holderOrder {
                  id
                  customer {
                    id
                    badge
                  }
                  ... @include(if: $include) {
                    weight
                    seal
                    holderPrice
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.False(gateway.Interactions.ContainsKey("seals"));
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Require_Should_ReturnHolderPrice_When_NestedOrderIsSelectedTwice(bool includeAgain)
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!, $includeAgain: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  stock
                  holderOrder {
                    id
                    holderPrice
                  }
                  ... @include(if: $includeAgain) {
                    holderOrder {
                      id
                      holderPrice
                    }
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["include"] = true,
                ["includeAgain"] = includeAgain
            });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result, postFix: includeAgain ? "Included" : "Excluded");
    }

    [Fact]
    public async Task Require_Should_RequestOnlyOrders_When_NestedOrderAndStockAreExcluded()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  holderOrder {
                    id
                  }
                  stock
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("orders", Assert.Single(gateway.Interactions).Key);
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_RequestOnlyOrders_When_TariffIsExcludedWithNestedOrderAndStock()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                ... @include(if: $include) {
                  stock
                  tariff
                  holderOrder {
                    id
                    holderPrice
                  }
                }
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        Assert.Equal("orders", Assert.Single(gateway.Interactions).Key);
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReturnSealOfOtherOrder_When_NestedFragmentIsExcluded()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($include: Boolean!) {
              firstOrder {
                id
                holderOrder {
                  id
                  ... @include(if: $include) {
                    weight
                    seal
                    holderPrice
                  }
                }
              }
              other: firstOrder {
                id
                weight
                seal
                holderPrice
              }
            }
            """,
            variables: new Dictionary<string, object?> { ["include"] = false });

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private Task<Gateway> CreateGatewayAsync()
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b
                        .AddQueryType<Orders.Query>()
                        .AddType<Orders.Customer>()
                        .AddType<Orders.Company>())),
                ("prices", CreateSourceSchema("prices", b => b.AddQueryType<Prices.Query>())),
                ("seals", CreateSourceSchema("seals", b => b.AddQueryType<Seals.Query>())),
                ("tariffs", CreateSourceSchema("tariffs", b => b.AddQueryType<Tariffs.Query>())),
                ("stocks", CreateSourceSchema("stocks", b => b.AddQueryType<Stocks.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    public static class Orders
    {
        public sealed class Query
        {
            public Order GetFirstOrder() => new("o1");

            [Lookup, Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup, Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public int? Weight => GetNumber(Id);

            [Shareable]
            public Customer? Customer => new("c" + Id[1..]);

            public IHolder? Holder => Id == "o3" ? new Company("m3") : new Customer("c" + Id[1..]);
        }

        [InterfaceType("Holder")]
        public interface IHolder
        {
            string Id { get; }
        }

        [EntityKey("id")]
        public sealed record Customer(string Id) : IHolder
        {
            public IHolder? Boss => new Customer(Id);
        }

        public sealed record Company(string Id) : IHolder;
    }

    public static class Prices
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Order? GetOrderById(string id) => new(id);

            [Lookup, Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            [Shareable]
            public string Sku => "s" + GetNumber(Id);

            public int? Zone => GetNumber(Id) + 30;

            public Order? GetHolderOrder([Require("holder<Customer>.discount")] int? discount)
                => new("o" + ((discount / 10) + 1));

            public int? GetHolderPrice([Require("holder<Customer>.discount")] int? discount)
                => (GetNumber(Id) * 100) + discount;
        }

        [EntityKey("id")]
        public sealed record Customer(string Id)
        {
            public int? Discount => GetNumber(Id) * 10;

            [Shareable]
            public string? GetBadge([Require("boss<Customer>.id")] string? boss) => "Badge of " + boss;
        }
    }

    public static class Seals
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Order? GetOrderByBadge([Is("customer.badge")] string? badge) => new(new Customer(badge));
        }

        public sealed record Order([property: Shareable] Customer? Customer)
        {
            public string? Seal => "Seal of " + Customer?.Badge;
        }

        public sealed record Customer([property: Shareable] string? Badge);
    }

    public static class Tariffs
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Order(string Id)
        {
            public int? GetTariff([Require("zone")] int? zone) => (GetNumber(Id) * 100) + zone;
        }
    }

    public static class Stocks
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Order? GetOrderBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Order(string Sku)
        {
            public string? Stock => "Stock of " + Sku;
        }
    }

    private static int GetNumber(string id) => int.Parse(id[1..]);
}
