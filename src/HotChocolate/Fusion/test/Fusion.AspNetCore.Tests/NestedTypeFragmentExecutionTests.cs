using System.Text.Json;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class NestedTypeFragmentExecutionTests : FusionTestBase
{
    private static readonly JsonSerializerOptions s_indentedJsonOptions = new() { WriteIndented = true };

    [Fact]
    public async Task Execute_Should_ReturnNestedFieldsByItem_When_FragmentMatchesOnlyCrate()
    {
        // arrange
        using var orders = CreateOrders();
        using var shipping = CreateSourceSchema(
            "shipping", b => b.AddQueryType<Shipping.Query>().AddType<Shipping.Box>().AddType<Shipping.Heavy>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping)], enableGlobalObjectIdentification: false);

        // act
        var data = await ReadData(gateway, """
            { orders { nr box { sku ... on Heavy { heavyCost ... on Crate { label } } } } }
            """);

        // assert
        data.MatchInlineSnapshot(
            """
            {
              "orders": [
                {
                  "nr": 2,
                  "box": {
                    "sku": "b2",
                    "heavyCost": "hc b2"
                  }
                },
                {
                  "nr": 3,
                  "box": {
                    "sku": "t3"
                  }
                },
                {
                  "nr": 1,
                  "box": {
                    "sku": "c1",
                    "heavyCost": "hc c1",
                    "label": "label c1"
                  }
                }
              ]
            }
            """);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Execute_Should_RespectNestedFragmentCondition_When_SiblingFragmentHasNoCondition(bool include)
    {
        // arrange
        using var orders = CreateOrders();
        using var shipping = CreateSourceSchema(
            "shipping", b => b.AddQueryType<Shipping.Query>().AddType<Shipping.Box>().AddType<Shipping.Heavy>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping)], enableGlobalObjectIdentification: false);

        // act
        var data = await ReadData(
            gateway,
            """
            query($include: Boolean!) {
              orders {
                nr
                box {
                  sku
                  ... on Heavy {
                    heavyCost
                    ... on Crate { label }
                    ... on Crate @include(if: $include) { grade }
                  }
                }
              }
            }
            """,
            new Dictionary<string, object?> { ["include"] = include });

        // assert
        if (include)
        {
            data.MatchInlineSnapshot(
                """
                {
                  "orders": [
                    {
                      "nr": 2,
                      "box": {
                        "sku": "b2",
                        "heavyCost": "hc b2"
                      }
                    },
                    {
                      "nr": 3,
                      "box": {
                        "sku": "t3"
                      }
                    },
                    {
                      "nr": 1,
                      "box": {
                        "sku": "c1",
                        "heavyCost": "hc c1",
                        "label": "label c1",
                        "grade": "grade c1"
                      }
                    }
                  ]
                }
                """);
        }
        else
        {
            data.MatchInlineSnapshot(
                """
                {
                  "orders": [
                    {
                      "nr": 2,
                      "box": {
                        "sku": "b2",
                        "heavyCost": "hc b2"
                      }
                    },
                    {
                      "nr": 3,
                      "box": {
                        "sku": "t3"
                      }
                    },
                    {
                      "nr": 1,
                      "box": {
                        "sku": "c1",
                        "heavyCost": "hc c1",
                        "label": "label c1"
                      }
                    }
                  ]
                }
                """);
        }
    }

    [Fact]
    public async Task Execute_Should_ReturnRequiredFieldsByItem_When_FragmentsOverlapOnCrate()
    {
        // arrange
        using var orders = CreateOrders();
        using var shipping = CreateSourceSchema(
            "shipping", b => b.AddQueryType<WeightedShipping.Query>()
                .AddType<WeightedShipping.Heavy>().AddType<WeightedShipping.Wide>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping)], enableGlobalObjectIdentification: false);

        // act
        var data = await ReadData(gateway, """
            { orders { nr box { sku ... on Heavy { heavyCost ... on Wide { wideCost } } } } }
            """);

        // assert
        data.MatchInlineSnapshot(
            """
            {
              "orders": [
                {
                  "nr": 2,
                  "box": {
                    "sku": "b2",
                    "heavyCost": "b2:202"
                  }
                },
                {
                  "nr": 3,
                  "box": {
                    "sku": "t3"
                  }
                },
                {
                  "nr": 1,
                  "box": {
                    "sku": "c1",
                    "heavyCost": "c1:101",
                    "wideCost": "c1:101"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_ScopeLookupKey_When_OnlyTinCanProvideIt()
    {
        // arrange
        using var orders = CreateOrders();
        using var shipping = CreateSourceSchema(
            "shipping", b => b.AddQueryType<Shipping.ByCodeQuery>().AddType<Shipping.Heavy>());
        using var codes = CreateSourceSchema("codes", b => b.AddQueryType<Codes.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping), ("codes", codes)], enableGlobalObjectIdentification: false);

        // act
        var data = await ReadData(gateway, """
            { orders { nr box { sku ... on Heavy { heavyCost } } } }
            """);

        // assert
        data.MatchInlineSnapshot(
            """
            {
              "orders": [
                {
                  "nr": 2,
                  "box": {
                    "sku": "b2",
                    "heavyCost": "hc b2"
                  }
                },
                {
                  "nr": 3,
                  "box": {
                    "sku": "t3",
                    "heavyCost": "hc t3"
                  }
                },
                {
                  "nr": 1,
                  "box": {
                    "sku": "c1",
                    "heavyCost": "hc c1"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task Execute_Should_ReturnNestedFieldByItem_When_TinNeedsTwoLookups()
    {
        // arrange
        using var orders = CreateOrders();
        using var shipping = CreateSourceSchema(
            "shipping", b => b.AddQueryType<Shipping.WithCodeQuery>().AddType<Shipping.Heavy>());
        using var labels = CreateSourceSchema("labels", b => b.AddQueryType<Labels.Query>());
        using var gateway = await CreateCompositeSchemaAsync(
            [("orders", orders), ("shipping", shipping), ("labels", labels)], enableGlobalObjectIdentification: false);

        // act
        var data = await ReadData(gateway, """
            { orders { nr box { sku ... on Heavy { heavyCost ... on Tin { tag } } } } }
            """);

        // assert
        data.MatchInlineSnapshot(
            """
            {
              "orders": [
                {
                  "nr": 2,
                  "box": {
                    "sku": "b2",
                    "heavyCost": "hc b2"
                  }
                },
                {
                  "nr": 3,
                  "box": {
                    "sku": "t3",
                    "heavyCost": "hc t3",
                    "tag": "tag t3"
                  }
                },
                {
                  "nr": 1,
                  "box": {
                    "sku": "c1",
                    "heavyCost": "hc c1"
                  }
                }
              ]
            }
            """);
    }

    private Microsoft.AspNetCore.TestHost.TestServer CreateOrders()
        => CreateSourceSchema(
            "orders",
            b => b.AddQueryType<Orders.Query>(),
            configureServices: s => s.AddSingleton<Orders.Sequence>());

    private static async Task<string> ReadData(
        Gateway gateway,
        string query,
        IReadOnlyDictionary<string, object?>? variables = null)
    {
        var cancellationToken = TestContext.Current.CancellationToken;
        using var client = GraphQLHttpClient.Create(gateway.CreateClient());
        using var result = await client.PostAsync(
            new OperationRequest(query, variables: variables),
            new Uri("http://localhost:5000/graphql"),
            cancellationToken);
        using var response = await result.ReadAsResultAsync(cancellationToken);
        Assert.Equal(JsonValueKind.Undefined, response.Errors.ValueKind);
        return JsonSerializer.Serialize(response.Data, s_indentedJsonOptions);
    }

    public static class Orders
    {
        public sealed class Sequence
        {
            private int _calls;

            public Order[] Next()
            {
                Order[] orders = [new(1, new Crate("c1")), new(2, new Bag("b2")), new(3, new Tin("t3"))];
                var offset = Interlocked.Increment(ref _calls);
                return [.. orders[offset..], .. orders[..offset]];
            }
        }

        public sealed class Query
        {
            public Order[] GetOrders([Service] Sequence sequence) => sequence.Next();

            [Lookup, Internal]
            public Crate GetOCrate(string sku) => new(sku);

            [Lookup, Internal]
            public Bag GetOBag(string sku) => new(sku);

            [Lookup, Internal]
            public Tin GetOTin(string sku) => new(sku);
        }

        public sealed record Order(int Nr, IBox Box);

        public interface IBox
        {
            string Sku { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : IBox
        {
            public int Weight => 101;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : IBox
        {
            public int Weight => 202;
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku) : IBox
        {
            public int Weight => 303;
        }
    }

    public static class Shipping
    {
        public sealed class Query
        {
            [Lookup]
            public Crate GetCrateBySku(string sku) => new(sku);

            [Lookup]
            public Bag GetBagBySku(string sku) => new(sku);

            [Lookup]
            public Tin GetTinBySku(string sku) => new(sku);
        }

        [GraphQLName("Query")]
        public sealed class ByCodeQuery
        {
            [Lookup]
            public Crate GetCrateBySku(string sku) => new(sku);

            [Lookup]
            public Bag GetBagBySku(string sku) => new(sku);

            [Lookup]
            public TinByCode GetTinByCode(string code) => new(code);
        }

        [GraphQLName("Query")]
        public sealed class WithCodeQuery
        {
            [Lookup]
            public Crate GetCrateBySku(string sku) => new(sku);

            [Lookup]
            public Bag GetBagBySku(string sku) => new(sku);

            [Lookup]
            public TinWithCode GetTinBySku(string sku) => new(sku);
        }

        public interface Box
        {
            string Sku { get; }

            string? Label { get; }
        }

        public interface Heavy
        {
            string? HeavyCost { get; }
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Box, Heavy
        {
            public string? Label => "label " + Sku;

            public string? HeavyCost => "hc " + Sku;

            public string? Grade => "grade " + Sku;
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Box, Heavy
        {
            public string? Label => "label " + Sku;

            public string? HeavyCost => "hc " + Sku;
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku) : Box
        {
            public string? Label => "label " + Sku;
        }

        [GraphQLName("Tin"), EntityKey("code")]
        public sealed record TinByCode(string Code) : Heavy
        {
            [Shareable]
            public string Sku => "t" + Code[1..];

            public string? HeavyCost => "hc " + Sku;
        }

        [GraphQLName("Tin"), EntityKey("sku")]
        public sealed record TinWithCode(string Sku) : Box, Heavy
        {
            [Shareable]
            public string Code => "k" + Sku[1..];

            public string? Label => "label " + Sku;

            public string? HeavyCost => "hc " + Sku;
        }
    }

    public static class WeightedShipping
    {
        public sealed class Query
        {
            [Lookup]
            public Crate GetCrateBySku(string sku) => new(sku);

            [Lookup]
            public Bag GetBagBySku(string sku) => new(sku);

            [Lookup]
            public Tin GetTinBySku(string sku) => new(sku);
        }

        public interface Heavy
        {
            string? GetHeavyCost();
        }

        public interface Wide
        {
            string? GetWideCost();
        }

        [EntityKey("sku")]
        public sealed record Crate(string Sku) : Heavy, Wide
        {
            string? Heavy.GetHeavyCost() => null;

            string? Wide.GetWideCost() => null;

            public string? GetHeavyCost([Require("weight")] int? weight) => $"{Sku}:{weight}";

            public string? GetWideCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Bag(string Sku) : Heavy
        {
            string? Heavy.GetHeavyCost() => null;

            public string? GetHeavyCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku) : Wide
        {
            string? Wide.GetWideCost() => null;

            public string? GetWideCost([Require("weight")] int? weight) => $"{Sku}:{weight}";
        }
    }

    public static class Codes
    {
        public sealed class Query
        {
            [Lookup, Internal]
            public Tin GetTinBySku(string sku) => new(sku);
        }

        [EntityKey("sku")]
        public sealed record Tin(string Sku)
        {
            [Shareable]
            public string Code => "k" + Sku[1..];
        }
    }

    public static class Labels
    {
        public sealed class Query
        {
            [Lookup]
            public Tin GetTinByCode(string code) => new(code);
        }

        [EntityKey("code")]
        public sealed record Tin(string Code)
        {
            [Shareable]
            public string Sku => "t" + Code[1..];

            public string? Tag => "tag " + Sku;
        }
    }
}
