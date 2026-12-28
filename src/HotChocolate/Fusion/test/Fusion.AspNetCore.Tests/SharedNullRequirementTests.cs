using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class SharedNullRequirementTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_UseNullInputs_When_SharedObjectOrListIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(new Scenario());

        // act
        using var response = await ExecuteAsync(gateway, "{ items { sku costW costList } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "i1",
                    "costW": "101",
                    "costList": "101"
                  },
                  {
                    "sku": "i2",
                    "costW": "null",
                    "costList": "null"
                  },
                  {
                    "sku": "i3",
                    "costW": "103",
                    "costList": "103"
                  }
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_Should_KeepRequirementsMissing_When_AnotherSourceFails(bool failFirst)
    {
        // arrange
        using var gateway = await CreateGatewayAsync(new Scenario(Fail: true, DelayA: failFirst));

        // act
        using var response = await ExecuteAsync(gateway, "{ items { sku costH dims { w h } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "i1",
                    "costH": "201",
                    "dims": {
                      "w": 101,
                      "h": 201
                    }
                  },
                  {
                    "sku": "i2",
                    "costH": null,
                    "dims": null
                  },
                  {
                    "sku": "i3",
                    "costH": "203",
                    "dims": {
                      "w": 103,
                      "h": 203
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "items",
                    1,
                    "costH"
                  ]
                },
                {
                  "message": "Height unavailable.",
                  "path": [
                    "items",
                    1,
                    "dims"
                  ]
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_UseNullInput_When_LookupReturnsNoEntity()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(new Scenario(NoEntity: true));

        // act
        using var response = await ExecuteAsync(gateway, "{ items { sku costH dims { h } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "i1",
                    "costH": "201",
                    "dims": {
                      "h": 201
                    }
                  },
                  {
                    "sku": "i2",
                    "costH": "null",
                    "dims": null
                  },
                  {
                    "sku": "i3",
                    "costH": "203",
                    "dims": {
                      "h": 203
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_UseNullInput_When_SiblingLookupIsSkipped()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(new Scenario(Skip: true));

        // act
        using var response = await ExecuteAsync(gateway, "{ items { sku costH dims { w h } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "items": [
                  {
                    "sku": "i1",
                    "costH": "201",
                    "dims": {
                      "w": 101,
                      "h": 201
                    }
                  },
                  {
                    "sku": "i2",
                    "costH": "null",
                    "dims": null
                  },
                  {
                    "sku": "i3",
                    "costH": "203",
                    "dims": {
                      "w": 103,
                      "h": 203
                    }
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_MatchSingleSourceTwin_When_NestedValueBelowInterfaceItemIsNull()
    {
        // arrange
        using var gateway = await CreateGatewayAsync(new Scenario());

        // act
        using var response = await ExecuteAsync(
            gateway,
            "{ interfaceItems { sku ... on Item { deepCost ownDeepCost } } }");

        // assert
        response.MatchInlineSnapshot(
            """
            {
              "data": {
                "interfaceItems": [
                  {
                    "sku": "i1",
                    "deepCost": "101",
                    "ownDeepCost": "101"
                  },
                  {
                    "sku": "i2",
                    "deepCost": "null",
                    "ownDeepCost": "null"
                  },
                  {
                    "sku": "i3",
                    "deepCost": "103",
                    "ownDeepCost": "103"
                  }
                ]
              }
            }
            """);
    }

    private async Task<Gateway> CreateGatewayAsync(Scenario scenario)
    {
        var root = CreateSourceSchema(
            "root",
            b => b.AddQueryType<Root.Query>().AddType<Root.Item>(),
            configureServices: s => s.AddSingleton(scenario));
        var a = CreateSourceSchema(
            "a",
            b => b.AddQueryType<ProviderA.Query>(),
            configureServices: s => s.AddSingleton(scenario));
        var b = CreateSourceSchema(
            "b",
            s => s.AddQueryType<ProviderB.Query>(),
            configureServices: s => s.AddSingleton(scenario));
        var costs = CreateSourceSchema("costs", b => b.AddQueryType<Costs.Query>());
        return await CreateCompositeSchemaAsync(
            [("root", root), ("a", a), ("b", b), ("costs", costs)],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false);
    }

    private static async Task<OperationResult> ExecuteAsync(Gateway gateway, string document)
    {
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var result = await client.PostAsync(
            document,
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        return await result.ReadAsResultAsync(TestContext.Current.CancellationToken);
    }

    public sealed record Scenario(bool Fail = false, bool DelayA = false, bool Skip = false, bool NoEntity = false);

    public static class Root
    {
        public sealed class Query
        {
            public Item[] GetItems([Service] Scenario scenario) =>
            [
                new("i1", "i1"),
                new("i2", scenario.Skip ? null : "i2"),
                new("i3", "i3")
            ];

            public IItem[] GetInterfaceItems([Service] Scenario scenario) => GetItems(scenario);
        }

        [InterfaceType("CatalogItem")]
        public interface IItem
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku, string? BKey) : IItem;
    }

    public static class ProviderA
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemAsync(string sku, [Service] Scenario scenario, CancellationToken ct)
            {
                if (scenario.Fail && scenario.DelayA)
                {
                    await Task.Delay(250, ct);
                }

                return new Item(sku);
            }
        }

        [Shareable]
        public sealed record Dims(int? W);

        [Shareable]
        public sealed record Shape(int? W);

        public sealed record Nested(Shape? Dims);

        public sealed record OwnDims(int? W);

        public sealed record OwnNested(OwnDims? Dims);

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            private int Width => 100 + int.Parse(Sku.AsSpan(1));

            [Shareable]
            public Dims? Dims => Sku == "i2" ? null : new(Width);

            public Shape[]? Shapes => Dims is { W: var width } ? [new Shape(width)] : null;

            public Nested Nested => new(Dims is { W: var width } ? new Shape(width) : null);

            public OwnNested OwnNested => new(Dims is { W: var width } ? new OwnDims(width) : null);
        }
    }

    public static class ProviderB
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public async Task<Item?> GetItemAsync(string bKey, [Service] Scenario scenario, CancellationToken ct)
            {
                if (scenario.Fail && !scenario.DelayA)
                {
                    await Task.Delay(250, ct);
                }

                return scenario.NoEntity && bKey == "i2" ? null : new Item(bKey, scenario.Fail);
            }
        }

        [Shareable]
        public sealed record Dims(int? H);

        [Shareable]
        public sealed record Shape(int? W);

        [EntityKey("sku")]
        public sealed record Item(string Sku, [property: GraphQLIgnore] bool Fail)
        {
            public Shape ExtraShape => new(0);

            [Shareable]
            public Dims? Dims => Fail && Sku == "i2"
                ? throw new GraphQLException("Height unavailable.")
                : new(200 + int.Parse(Sku.AsSpan(1)));
        }
    }

    public static class Costs
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItem(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item(string Sku)
        {
            public string? GetCostW([Require("dims.w")] int? width) => Format(width);

            public string? GetCostH([Require("dims.h")] int? height) => Format(height);

            public string? GetCostList([Require("shapes[w]")] int?[]? widths) => Format(widths?[0]);

            public string? GetDeepCost([Require("nested.dims.w")] int? width) => Format(width);

            public string? GetOwnDeepCost([Require("ownNested.dims.w")] int? width) => Format(width);

            private static string Format(int? value) => value?.ToString() ?? "null";
        }
    }
}
