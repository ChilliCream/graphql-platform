using System.Net;
using System.Text;
using HotChocolate.Language;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequireErrorPathTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_ReportErrorAtParentObject_When_RequiredFieldHasGeneratedAlias()
    {
        // arrange
        // The client field weight(unit:) forces a generated alias on the required weight.
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                item {
                  sku
                  weight(unit: "kg")
                  cost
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
    public async Task Execute_Should_ReportErrorAtParentObject_When_NonNullRequiredFieldIsNullWithError()
    {
        // arrange
        using var gateway = await CreateStrictGatewayAsync(
            """
            {
              "errors": [
                {
                  "message": "strictWeight of s2 failed",
                  "path": ["orders", 1, "item", "fusion__requirement_strictWeight_0"]
                }
              ],
              "data": {
                "orders": [
                  { "nr": 1, "item": { "sku": "s1", "strictWeight": 1002, "fusion__requirement_strictWeight_0": 2 } },
                  { "nr": 2, "item": { "sku": "s2", "strictWeight": 1002, "fusion__requirement_strictWeight_0": null } },
                  { "nr": 3, "item": { "sku": "s3", "strictWeight": 1002, "fusion__requirement_strictWeight_0": 2 } }
                ]
              }
            }
            """);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateStrictRequest();

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_ReportErrorAtParentObject_When_NonNullRequiredFieldIsNullWithoutError()
    {
        // arrange
        using var gateway = await CreateStrictGatewayAsync(
            """
            {
              "data": {
                "orders": [
                  { "nr": 1, "item": { "sku": "s1", "strictWeight": 1002, "fusion__requirement_strictWeight_0": 2 } },
                  { "nr": 2, "item": { "sku": "s2", "strictWeight": 1002, "fusion__requirement_strictWeight_0": null } },
                  { "nr": 3, "item": { "sku": "s3", "strictWeight": 1002, "fusion__requirement_strictWeight_0": 2 } }
                ]
              }
            }
            """);
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = CreateStrictRequest();

        // act
        using var result = await client.PostAsync(
            request,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);

        // assert
        await MatchSnapshotAsync(gateway, request, result);
    }

    [Fact]
    public async Task Execute_Should_KeepErrorPath_When_RequiredFieldHasNoGeneratedAlias()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                item {
                  sku
                  cost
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
    public async Task Execute_Should_KeepErrorPath_When_ClientAliasLooksGenerated()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                item {
                  sku
                  fusion__requirement_weight_0: weight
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
    public async Task Execute_Should_ReportErrorAtParentObject_When_FieldBelowRequiredObjectFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                item {
                  sku
                  part(unit: "kg") {
                    size
                  }
                  partCost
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
    public async Task Execute_Should_ReportErrorAtParentObject_When_NonNullFieldBelowRequiredObjectFails()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                item {
                  sku
                  part(unit: "kg") {
                    strictSize
                  }
                  strictPartCost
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
    public async Task Execute_Should_ReportErrorAtListItem_When_RequiredFieldOfListItemHasGeneratedAlias()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                items {
                  sku
                  weight(unit: "kg")
                  cost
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
    public async Task Execute_Should_ReportErrorAtParentObject_When_RequiredListHasGeneratedAlias()
    {
        // arrange
        using var gateway = await CreateGatewayAsync();
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        var request = new OperationRequest(
            """
            {
              orders {
                nr
                item {
                  sku
                  scores(unit: "kg")
                  scoreCost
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

    private Task<Gateway> CreateGatewayAsync()
        => CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema("orders", b => b.AddQueryType<Orders.Query>())),
                ("shipping", CreateSourceSchema("shipping", b => b.AddQueryType<Shipping.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    private Task<Gateway> CreateStrictGatewayAsync(string ordersResponse)
        => CreateCompositeSchemaAsync(
            [
                (
                    "orders",
                    CreateSourceSchema(
                        "orders",
                        """
                        type Query {
                          orders: [Order!]!
                        }

                        type Order {
                          nr: Int!
                          item: Item
                        }

                        type Item @key(fields: "sku") {
                          sku: String!
                          strictWeight(unit: String): Int!
                        }
                        """,
                        mockHttpResponse: _ => Task.FromResult(
                            new HttpResponseMessage(HttpStatusCode.OK)
                            {
                                Content = new StringContent(ordersResponse, Encoding.UTF8, "application/json")
                            }))),
                ("shipping", CreateSourceSchema("shipping", b => b.AddQueryType<StrictShipping.Query>()))
            ],
            enableGlobalObjectIdentification: false);

    private static OperationRequest CreateStrictRequest()
        => new(
            """
            {
              orders {
                nr
                item {
                  sku
                  strictWeight(unit: "kg")
                  strictCost
                }
              }
            }
            """,
            onError: ErrorHandlingMode.Null);

    private static class Orders
    {
        public sealed class Query
        {
            public Order[] GetOrders() => [new(1), new(2), new(3)];
        }

        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");

            public Item[] Items => [new("s1"), new("s2"), new("s3")];
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public int? GetWeight(string? unit)
                => Fails(unit) ? throw Failure("weight") : Sku.Length + (unit is null ? 0 : 1000);

            public Part? GetPart(string? unit) => new(Sku, unit);

            public int?[]? GetScores(string? unit)
                => Fails(unit) ? throw Failure("scores") : [1, 2];

            private bool Fails(string? unit) => unit is null && Sku == "s2";

            private GraphQLException Failure(string field) => new($"{field} of {Sku} failed");
        }

        public sealed record Part(string Sku, string? Unit)
        {
            public int? GetSize() => Fails ? throw Failure("size") : 7;

            public int GetStrictSize() => Fails ? throw Failure("strictSize") : 8;

            private bool Fails => Unit is null && Sku == "s2";

            private GraphQLException Failure(string field) => new($"{field} of {Sku} failed");
        }
    }

    private static class Shipping
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string? GetCost([Require("weight")] int? weight) => $"{Sku}:{weight}";

            public string? GetPartCost([Require("part.size")] int? size) => $"{Sku}:{size}";

            public string? GetStrictPartCost([Require("part.strictSize")] int? size) => $"{Sku}:{size}";

            public string? GetScoreCost([Require("scores")] int?[]? scores)
                => $"{Sku}:{scores?.Length}";
        }
    }

    private static class StrictShipping
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string? GetStrictCost([Require("strictWeight")] int? weight) => $"{Sku}:{weight}";
        }
    }
}
