using System.Collections.Concurrent;
using HotChocolate.Fusion.Diagnostics;
using HotChocolate.Fusion.Execution;
using HotChocolate.Fusion.Execution.Nodes;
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

    [Fact]
    public async Task Require_Should_NotStartSecondMutationField_When_FirstMissesRequiredValue()
    {
        // arrange
        var listener = new StartedNodeListener();
        using var b = CreateSourceSchema("b", b => b.AddQueryType<ItemNames.Query>(), isOffline: true);
        using var c = CreateSourceSchema(
            "c",
            b => b.AddQueryType<Items.Query>().AddMutationType<Items.Mutation>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("b", b), ("c", c)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => listener),
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            mutation {
              first: createItem(id: "1") {
                id
                label
              }
              second: createItem(id: "2") {
                id
              }
            }
            """);

        // act
        using var result = await PostAsync(client, request);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
        Assert.Equal(["c", "b"], listener.SchemaNames);
    }

    [Theory]
    [InlineData("c")]
    [InlineData("e")]
    public async Task Require_Should_ReportSameError_When_LookupsMissTheirValuesInAnyOrder(string firstLookup)
    {
        // arrange
        // the value for the other lookup fails after the first lookup has completed
        var order = new LookupOrder(firstLookup);
        using var a = CreateSourceSchema(
            "a",
            b => b.AddQueryType<FailingDiscounts.Query>(),
            configureServices: services => services.AddSingleton(order));
        using var b = CreateSourceSchema("b", b => b.AddQueryType<OrdersWithoutLookup.Query>());
        using var c = CreateSourceSchema("c", b => b.AddQueryType<NonNullTaxes.Query>());
        using var d = CreateSourceSchema(
            "d",
            b => b.AddQueryType<FailingLevels.Query>(),
            configureServices: services => services.AddSingleton(order));
        using var e = CreateSourceSchema("e", b => b.AddQueryType<NonNullShipping.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("a", a), ("b", b), ("c", c), ("d", d), ("e", e)],
            configureGatewayBuilder: b => b.AddDiagnosticEventListener(_ => order),
            enableGlobalObjectIdentification: false);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              firstOrder {
                id
                tax
                shippingCost
              }
            }
            """);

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

    private sealed class StartedNodeListener : FusionExecutionDiagnosticEventListener
    {
        public ConcurrentQueue<string> SchemaNames { get; } = new();

        public override IDisposable ExecuteOperationNode(
            OperationPlanContext context,
            OperationExecutionNode node,
            string schemaName)
        {
            SchemaNames.Enqueue(schemaName);
            return base.ExecuteOperationNode(context, node, schemaName);
        }

        public override IDisposable ExecuteOperationBatchNode(
            OperationPlanContext context,
            OperationBatchExecutionNode node,
            string schemaName)
        {
            SchemaNames.Enqueue(schemaName);
            return base.ExecuteOperationBatchNode(context, node, schemaName);
        }
    }

    public sealed class LookupOrder(string firstLookup) : FusionExecutionDiagnosticEventListener
    {
        private readonly FirstLookupScope _scope = new();

        public Task WaitForTurnAsync(string lookup)
            => lookup == firstLookup
                ? Task.CompletedTask
                : _scope.Completed.Task.WaitAsync(TimeSpan.FromSeconds(30));

        public override IDisposable ExecuteOperationNode(
            OperationPlanContext context,
            OperationExecutionNode node,
            string schemaName)
            => schemaName == firstLookup ? _scope : base.ExecuteOperationNode(context, node, schemaName);

        private sealed class FirstLookupScope : IDisposable
        {
            public TaskCompletionSource Completed { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public void Dispose() => Completed.TrySetResult();
        }
    }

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

    // b returns the order o1 and has no lookup for it.
    public static class OrdersWithoutLookup
    {
        public sealed class Query
        {
            public Order GetFirstOrder() => new("o1", new Customer("c1"));
        }

        public sealed record Order([property: Shareable] string Id, Customer? Customer);

        public sealed record Customer([property: Shareable] string Id);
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

    // a fails for the discount of each customer, which the tax requires.
    public static class FailingDiscounts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        public sealed record Customer([property: Shareable] string Id)
        {
            public async Task<int?> GetDiscount([Service] LookupOrder order)
            {
                await order.WaitForTurnAsync("c");
                throw new GraphQLException("The discount is not available.");
            }
        }
    }

    // c serves the non-null tax of each order.
    public static class NonNullTaxes
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        public sealed record Order([property: Shareable] string Id)
        {
            public int GetTax([Require("customer.discount")] int? discount) => discount ?? 0;
        }
    }

    // d fails for the level of each customer, which the shipping cost requires.
    public static class FailingLevels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Customer? GetCustomerById(string id) => new(id);
        }

        public sealed record Customer([property: Shareable] string Id)
        {
            public async Task<int?> GetLevel([Service] LookupOrder order)
            {
                await order.WaitForTurnAsync("e");
                throw new GraphQLException("The level is not available.");
            }
        }
    }

    // e serves the non-null shipping cost of each order.
    public static class NonNullShipping
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById(string id) => new(id);
        }

        public sealed record Order([property: Shareable] string Id)
        {
            public int GetShippingCost([Require("customer.level")] int? level) => level ?? 0;
        }
    }
}
