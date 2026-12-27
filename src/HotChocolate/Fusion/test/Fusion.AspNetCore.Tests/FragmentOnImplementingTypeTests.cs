using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static HotChocolate.Fusion.RequireOnInterfaceFieldTests;

namespace HotChocolate.Fusion;

public sealed class FragmentOnImplementingTypeTests : FusionTestBase
{
    [Fact]
    public async Task Fragment_Should_ReturnWeight_When_InterfaceFieldComesFromAnotherSourceSchema()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateLabelGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    weight
                  }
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
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Fragment_Should_ReturnWeight_When_TwoTypesSelectTheFieldInTheirFragments()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateLabelGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    weight
                  }
                  ... on Bag {
                    weight
                  }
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
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Fragment_Should_ReturnWeight_When_FieldInTheFragmentHasAnAlias()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateLabelGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  label
                  ... on Crate {
                    w: weight
                  }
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
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_FragmentSelectsAnotherField()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCostGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  boxCost
                  ... on Crate {
                    weight
                  }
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
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_FragmentSelectsTheFieldAgain()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCostGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  boxCost
                  ... on Crate {
                    boxCost
                  }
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
        Assert.Equal(1, orderList.Calls);
    }

    [Fact]
    public async Task Require_Should_ReturnCostOfEachBox_When_FragmentSelectsTheFieldWithAnAlias()
    {
        // arrange
        var orderList = new OrderList();
        using var gateway = await CreateCostGatewayAsync(orderList);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                box {
                  sku
                  boxCost
                  ... on Crate {
                    c: boxCost
                  }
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
        Assert.Equal(1, orderList.Calls);
    }

    private Task<Gateway> CreateLabelGatewayAsync(OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema(orderList)),
                ("labels", CreateSourceSchema("labels", b => b
                    .AddQueryType<Labels.Query>()
                    .AddType<Labels.IBox>()
                    .AddType<Labels.Crate>()
                    .AddType<Labels.Bag>()))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreateCostGatewayAsync(OrderList orderList)
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateOrdersSchema(orderList)),
                ("shipping", CreateSourceSchema("shipping", b => b
                    .AddQueryType<TwoTypeShipping.Query>()
                    .AddType<TwoTypeShipping.IBox>()
                    .AddType<TwoTypeShipping.Crate>()
                    .AddType<TwoTypeShipping.Bag>()))
            ],
            enableGlobalObjectIdentification: false);

    private TestServer CreateOrdersSchema(OrderList orderList)
        => CreateSourceSchema(
            "orders",
            b => b
                .AddQueryType<TwoTypeOrders.Query>()
                .AddType<TwoTypeOrders.Crate>()
                .AddType<TwoTypeOrders.Bag>(),
            configureServices: services => services.AddSingleton(orderList));

    // The labels source schema declares only the label on the interface.
    private static class Labels
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Crate? GetCrateBySku(string sku) => new(sku);

            [Lookup]
            [Internal]
            public Bag? GetBagBySku(string sku) => new(sku);
        }

        [InterfaceType("Box")]
        public interface IBox
        {
            string? Label { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public string? Label => $"label {Sku}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public string? Label => $"label {Sku}";
        }
    }
}
