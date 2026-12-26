using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireUnfetchedTargetTests : FusionTestBase
{
    [Fact]
    public async Task Require_Should_KeepOrder_When_TwoSchemasRequireValueOfOfflineSchema()
    {
        // arrange
        using var a = CreateSourceSchema("a", b => b.AddQueryType<Prices.Query>(), isOffline: true);
        using var b = CreateSourceSchema(
            "b",
            b => b.AddQueryType<Orders.Query>().AddType<Orders.Customer>().AddType<Orders.Company>());
        using var c = CreateSourceSchema("c", b => b.AddQueryType<Taxes.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("a", a), ("b", b), ("c", c)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              firstOrder {
                id
                price
                tax
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_ReportMissingValue_When_TypedPathOfOtherFieldDoesNotMatch()
    {
        // arrange
        using var a = CreateSourceSchema("a", b => b.AddQueryType<Prices.Query>(), isOffline: true);
        using var b = CreateSourceSchema(
            "b",
            b => b.AddQueryType<Orders.Query>().AddType<Orders.Customer>().AddType<Orders.Company>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("a", a), ("b", b)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                points
                bossPrice
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Require_Should_KeepMutationResult_When_DeferredFieldRequiresValueOfOfflineSchema()
    {
        // arrange
        using var b = CreateSourceSchema("b", b => b.AddQueryType<ItemNames.Query>());
        using var c = CreateSourceSchema(
            "c",
            b => b.AddQueryType<Items.Query>().AddMutationType<Items.Mutation>());
        using var e = CreateSourceSchema("e", b => b.AddQueryType<ItemTaxes.Query>());
        using var h = CreateSourceSchema("h", b => b.AddQueryType<ItemPrices.Query>(), isOffline: true);
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("e", e), ("h", h)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              createItem(id: "2") {
                id
                ... @defer {
                  id
                  label
                  tax
                }
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result, stableStream: true);
    }

    [Fact]
    public async Task Lookup_Should_ReturnVendorName_When_OtherSelectionOfVendorIsExcluded()
    {
        // arrange
        // the excluded step completes before d answers the lookup of the included selection
        using var b = CreateSourceSchema("b", b => b.AddQueryType<ItemNames.Query>());
        using var c = CreateSourceSchema(
            "c",
            b => b.AddQueryType<Items.Query>().AddMutationType<Items.Mutation>());
        using var d = CreateSourceSchema("d", b => b.AddQueryType<Vendors.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c), ("d", d)],
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            query($includeFirst: Boolean!, $includeSecond: Boolean!) {
              items {
                id
                vendor @include(if: $includeFirst) {
                  id
                  name
                }
                vendor @include(if: $includeSecond) {
                  id
                  name
                }
              }
            }
            """,
            variables: new Dictionary<string, object?>
            {
                ["includeFirst"] = true,
                ["includeSecond"] = false
            });

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    private static Task<GraphQLHttpResponse> PostAsync(GraphQLHttpClient client, OperationRequest request)
        => client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

    // b lists the orders o1 and o2; the boss of the customer of o2 is a company.
    public static class Orders
    {
        [UnionType("Boss")]
        public interface IBoss;

        public sealed class Query
        {
            public Order GetFirstOrder() => new("o1", new Customer("c1"));

            public List<Order> GetOrders() => [new("o1", new Customer("c1")), new("o2", new Customer("c2"))];

            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id, new Customer("c" + id[1..]));
        }

        public sealed record Order([property: Shareable] string Id, Customer? Customer);

        public sealed record Customer([property: Shareable] string Id) : IBoss
        {
            public IBoss? GetBoss() => Id == "c1" ? new Customer("c3") : new Company("Acme");
        }

        public sealed record Company(string? Name) : IBoss;
    }

    // c serves the tax of each order.
    public static class Taxes
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        public sealed record Order([property: Shareable] string Id)
        {
            public int? GetTax([Require("customer.discount")] int? discount) => discount + 1;
        }
    }

    // a serves the prices and points of each order and the discount and level of each customer.
    public static class Prices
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

        public sealed record Order([property: Shareable] string Id)
        {
            public int? GetPrice([Require("customer.discount")] int? discount) => discount + 100;

            public int? GetPoints([Require("customer.level")] int? level) => level * 100;

            public int? GetBossPrice([Require("customer.boss<Customer>.discount")] int? discount) => discount + 200;
        }

        public sealed record Customer([property: Shareable] string Id)
        {
            public int? Discount => 10;

            public int? Level => 3;
        }
    }

    // b serves the owner name and the sku of each item.
    public static class ItemNames
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Id)
        {
            public string? OwnerName => "Owner of " + Id;

            [Shareable]
            public string Sku => "sku-" + Id;
        }
    }

    // c lists and creates the items and serves their label and vendor.
    public static class Items
    {
        public sealed class Query
        {
            public List<Item> GetItems() => [new("1"), new("2")];

            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string GetLabel([Require("ownerName")] string? name) => $"Label: {name}";

            public Vendor GetVendor([Require("ownerName")] string? name) => new($"Vendor: {name}");
        }

        public sealed record Vendor([property: Shareable] string Id);
    }

    // d serves the name of each vendor.
    public static class Vendors
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Vendor?> GetVendorById(string id)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100));
                return new Vendor(id);
            }
        }

        public sealed record Vendor([property: Shareable] string Id)
        {
            public string Name => "Name of " + Id;
        }
    }

    // e serves the tax of each item.
    public static class ItemTaxes
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemById(string id) => new(id);
        }

        public sealed record Item([property: Shareable] string Id)
        {
            public string? GetTax([Require("price")] string? price) => $"Tax: {price}";
        }
    }

    // h serves the price of each item, which it only finds by the sku.
    public static class ItemPrices
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Price => "Price of " + Sku;
        }
    }
}
