using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireInterfaceLookupKeyTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ReadDiscountFromLookup_When_SelectedInterfaceDoesNotDeclareKey()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                customer {
                  discount
                }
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
    }

    [Fact]
    public async Task Execute_Should_ResolvePrice_When_RequirementInterfaceDoesNotDeclareKey()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                price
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
    }

    [Fact]
    public async Task Execute_Should_ResolvePrice_When_RequirementParentIsReachedThroughInternalLookup()
    {
        // arrange
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<Orders.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b
                        .AddQueryType<OrderStatuses.Query>()
                        .AddType<People.Customer>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<Discounts.Query>()
                        .AddType<Discounts.IPerson>()
                        .AddType<Discounts.Customer>())),
                ("d", CreateSourceSchema("d", b => b.AddQueryType<OrderList.Query>()))
            ],
            enableGlobalObjectIdentification: false);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                id
                status
                price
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
    }

    private Task<Gateway> CreateGatewayAsync()
        => CreateCompositeSchemaAsync(
            [
                ("a", CreateSourceSchema("a", b => b.AddQueryType<Orders.Query>())),
                ("b", CreateSourceSchema(
                    "b",
                    b => b
                        .AddQueryType<People.Query>()
                        .AddType<People.Customer>())),
                ("c", CreateSourceSchema(
                    "c",
                    b => b
                        .AddQueryType<Discounts.Query>()
                        .AddType<Discounts.IPerson>()
                        .AddType<Discounts.Customer>()))
            ],
            enableGlobalObjectIdentification: false);

    // a prices an order at 100 minus the discount of its customer.
    public static class Orders
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById([GraphQLType<NonNullType<IdType>>] string id) => new(id);
        }

        public sealed class Order(string id)
        {
            [Shareable]
            [GraphQLType<NonNullType<IdType>>]
            public string Id => id;

            public int? GetPrice([Require("customer.discount")] int? discount)
                => discount is null ? null : 100 - discount;
        }
    }

    // b serves order 1 of customer c1 and order 2 of customer c2, and its Person has no id.
    public static class People
    {
        public sealed class Query
        {
            public List<Order> GetOrders() => [new("1", "c1"), new("2", "c2")];
        }

        public sealed class Order(string id, string customerId)
        {
            [Shareable]
            [GraphQLType<NonNullType<IdType>>]
            public string Id => id;

            public IPerson? Customer => new Customer(customerId);
        }

        [InterfaceType("Person")]
        public interface IPerson
        {
            string? Name { get; }
        }

        public sealed class Customer(string id) : IPerson
        {
            [Shareable]
            [GraphQLType<NonNullType<IdType>>]
            public string Id => id;

            [Shareable]
            public string? Name => id == "c1" ? "Ada" : "Bo";
        }
    }

    // b gives order 1 the status open and customer c1, and order 2 the status paid and customer c2.
    public static class OrderStatuses
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Order? GetOrderById([GraphQLType<NonNullType<IdType>>] string id) => new(id);
        }

        public sealed class Order(string id)
        {
            [Shareable]
            [GraphQLType<NonNullType<IdType>>]
            public string Id => id;

            public string? Status => id == "1" ? "open" : "paid";

            public People.IPerson? Customer => new People.Customer(id == "1" ? "c1" : "c2");
        }
    }

    // d serves the orders 1 and 2.
    public static class OrderList
    {
        public sealed class Query
        {
            public List<Order> GetOrders() => [new("1"), new("2")];
        }

        public sealed class Order(string id)
        {
            [Shareable]
            [GraphQLType<NonNullType<IdType>>]
            public string Id => id;
        }
    }

    // c gives customer c1 a discount of 5 and customer c2 a discount of 7.
    public static class Discounts
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Customer? GetCustomerById([GraphQLType<NonNullType<IdType>>] string id) => new(id);
        }

        [InterfaceType("Person")]
        public interface IPerson
        {
            int? Discount { get; }
        }

        public sealed class Customer(string id) : IPerson
        {
            [Shareable]
            [GraphQLType<NonNullType<IdType>>]
            public string Id => id;

            [Shareable]
            public string? Name => id == "c1" ? "Ada" : "Bo";

            public int? Discount => id == "c1" ? 5 : 7;
        }
    }
}
