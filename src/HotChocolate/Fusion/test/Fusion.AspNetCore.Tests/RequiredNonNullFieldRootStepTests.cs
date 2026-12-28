using System.Reflection;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using HotChocolate.Types.Descriptors;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class RequiredNonNullFieldRootStepTests : FusionTestBase
{
    [Fact]
    public async Task Execute_Should_NullFieldsFromSameSource_When_RequiredNonNullFieldFails()
    {
        // arrange
        const string query = "{ orders { nr item { note label box { name } cost } } }";
        const string control = "{ orders { nr item { note label box { name weight } } } }";

        // act
        using var result = await ExecuteAsync(query);
        using var controlResult = await ExecuteAsync(control);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "note": "note s1",
                      "label": "Label s1",
                      "box": {
                        "name": "Box s1"
                      },
                      "cost": "s1:1"
                    }
                  },
                  {
                    "nr": 2,
                    "item": {
                      "note": null,
                      "label": "Label s2",
                      "box": {
                        "name": "Box s2"
                      },
                      "cost": null
                    }
                  },
                  {
                    "nr": 3,
                    "item": {
                      "note": "note s3",
                      "label": "Label s3",
                      "box": {
                        "name": "Box s3"
                      },
                      "cost": "s3:3"
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                },
                {
                  "message": "A value that this field requires is not available.",
                  "path": [
                    "orders",
                    1,
                    "item",
                    "cost"
                  ]
                }
              ]
            }
            """);
        controlResult.MatchInlineSnapshot(
            """
            {
              "data": {
                "orders": [
                  {
                    "nr": 1,
                    "item": {
                      "note": "note s1",
                      "label": "Label s1",
                      "box": {
                        "name": "Box s1",
                        "weight": 1
                      }
                    }
                  },
                  {
                    "nr": 2,
                    "item": null
                  },
                  {
                    "nr": 3,
                    "item": {
                      "note": "note s3",
                      "label": "Label s3",
                      "box": {
                        "name": "Box s3",
                        "weight": 3
                      }
                    }
                  }
                ]
              },
              "errors": [
                {
                  "message": "weight of s2 failed",
                  "path": [
                    "orders",
                    1,
                    "item"
                  ]
                }
              ]
            }
            """);
    }

    private async Task<OperationResult> ExecuteAsync(string query)
    {
        var orderList = new OrderList();
        using var gateway = await CreateCompositeSchemaAsync(
            [
                ("orders", CreateSourceSchema(
                    "orders",
                    b => b.AddQueryType<Orders.Query>(),
                    configureServices: services => services.AddSingleton(orderList))),
                ("labels", CreateSourceSchema("labels", b => b.AddQueryType<Labels.Query>())),
                ("inventory", CreateSourceSchema("inventory", b => b.AddQueryType<Inventory.Query>())),
                ("costs", CreateSourceSchema("costs", b => b.AddQueryType<Costs.Query>()))
            ],
            enableGlobalObjectIdentification: false,
            includeOperationPlan: false,
            configureComposerOptions: options =>
            {
                string[] items =
                [
                    .. from root in new[] { "LABELS", "ORDERS" }
                    from item in new[] { "LABELS", "ORDERS" }
                    select $"{root}:Query.orders<Order> -> {item}:Order.item<Item>"
                ];
                options.Satisfiability.IgnoredNonAccessibleFields["Item.cost"] = [.. items];
                options.Satisfiability.IgnoredNonAccessibleFields["Box.weight"] =
                [
                    .. from item in items
                    from box in new[] { "LABELS", "ORDERS" }
                    select $"{item} -> {box}:Item.box<Box>"
                ];
            });
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var response = await client.PostAsync(
            new OperationRequest(query),
            new Uri("http://localhost:5000/graphql"),
            TestContext.Current.CancellationToken);
        return await response.ReadAsResultAsync(TestContext.Current.CancellationToken);
    }

    public sealed class OrderList
    {
        private int _calls;

        public Orders.Order[] Next()
            => (Interlocked.Increment(ref _calls) % 3) switch
            {
                1 => [new(1), new(2), new(3)],
                2 => [new(2), new(3), new(1)],
                _ => [new(3), new(1), new(2)]
            };
    }

    public sealed class ExternalFieldAttribute : ObjectFieldDescriptorAttribute
    {
        protected override void OnConfigure(
            IDescriptorContext context,
            IObjectFieldDescriptor descriptor,
            MemberInfo? member)
            => descriptor.Directive(External.Instance);
    }

    public static class Orders
    {
        public sealed class Query
        {
            [Shareable]
            public Order[] GetOrders([Service] OrderList orderList) => orderList.Next();
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            [Provides("box { weight }")]
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Note => $"note {Sku}";

            [ExternalField]
            public Box Box => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Sku)
        {
            [ExternalField]
            public int Weight => Sku == "s2" ? throw new GraphQLException("weight of s2 failed") : ReadWeight(Sku);
        }
    }

    public static class Labels
    {
        public sealed class Query
        {
            [Shareable]
            public Order[] GetOrders() => [new(1), new(2), new(3)];
        }

        [Shareable]
        public sealed record Order(int Nr)
        {
            public Item? Item => new($"s{Nr}");
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? Label => $"Label {Sku}";

            [Shareable]
            public Box Box => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Sku)
        {
            public string Name => $"Box {Sku}";
        }
    }

    public static class Inventory
    {
        public sealed class Query
        {
            [Internal]
            public Item[] GetStock() => [new("s1"), new("s2"), new("s3")];
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            [Shareable]
            public Box Box => new(Sku);
        }

        public sealed record Box([property: GraphQLIgnore] string Sku)
        {
            public int Weight => ReadWeight(Sku);
        }
    }

    public static class Costs
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item? GetItemBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Item([property: Shareable] string Sku)
        {
            public string? GetCost([Require("box.weight")] int weight) => $"{Sku}:{weight}";
        }
    }

    private static int ReadWeight(string sku) => int.Parse(sku.AsSpan(1));
}
