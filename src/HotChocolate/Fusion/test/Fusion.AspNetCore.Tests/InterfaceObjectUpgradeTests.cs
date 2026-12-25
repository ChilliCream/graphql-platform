using System.Collections.Concurrent;
using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion;

public sealed class InterfaceObjectUpgradeTests : FusionTestBase
{
    private const string SchemaA =
        """
        type Query {
          mediaById(id: ID!): Media @lookup
        }

        interface Media {
          id: ID!
          credits: Credits!
          tags: [String!]!
        }

        type Credits {
          director: String!
        }

        type Book implements Media @key(fields: "id") {
          id: ID!
          credits: Credits!
          tags: [String!]!
        }

        type Movie implements Media @key(fields: "id") {
          id: ID!
          credits: Credits!
          tags: [String!]!
        }
        """;

    private const string SchemaB =
        """
        type Query {
          trendingMedia: [Media!]!
          mediaByKey(id: ID!): Media @lookup @internal
        }

        type Media @interfaceObject @key(fields: "id") {
          id: ID!
          views: Int!
        }
        """;

    [Fact]
    public async Task Upgrade_Should_CompleteObjectField_When_StandInLeftItUndefined()
    {
        // arrange
        using var serverA = CreateSourceSchema("A", SchemaA);
        using var serverB = CreateSourceSchema("B", SchemaB);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              trendingMedia {
                __typename
                views
                credits {
                  director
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
    public async Task Upgrade_Should_CompleteListField_When_StandInLeftItUndefined()
    {
        // arrange
        using var serverA = CreateSourceSchema("A", SchemaA);
        using var serverB = CreateSourceSchema("B", SchemaB);

        using var gateway = await CreateCompositeSchemaAsync(
        [
            ("A", serverA),
            ("B", serverB)
        ]);

        using var client = GraphQLHttpClient.Create(gateway.CreateClient());

        var request = new OperationRequest(
            """
            query testQuery {
              trendingMedia {
                __typename
                views
                tags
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
    public async Task Upgrade_Should_KeepNestedObject_When_LaterLookupRequiresItsKey()
    {
        // arrange
        const string operation =
            """
            {
              items {
                x: label
                m: twin {
                  y: label
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 2, B: 3
            {"items":[{"x":"Label[Owner 1]","m":{"y":"Label[Owner 2]"}},{"x":"Label[Owner 2]","m":{"y":"Label[Owner 1]"}}]}
            """,
            """
            A: 2, B: 3
            {"items":[{"x":"Label[Owner 2]","m":{"y":"Label[Owner 1]"}},{"x":"Label[Owner 1]","m":{"y":"Label[Owner 2]"}}]}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_KeepFieldsOfEachItem_When_LookupTargetsTwoLevels()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                stock
                m: twin {
                  id
                  stock
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 1
            {"items":[{"id":"1","stock":"Stock 1","m":{"id":"2","stock":"Stock 2"}},{"id":"2","stock":"Stock 2","m":{"id":"1","stock":"Stock 1"}}]}
            """,
            """
            A: 1, B: 1
            {"items":[{"id":"2","stock":"Stock 2","m":{"id":"1","stock":"Stock 1"}},{"id":"1","stock":"Stock 1","m":{"id":"2","stock":"Stock 2"}}]}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_KeepFieldsOfEachItem_When_LookupTargetsThreeLevels()
    {
        // arrange
        const string operation =
            """
            {
              items {
                stock
                m: twin {
                  stock
                  n: twin {
                    stock
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 1
            {"items":[{"stock":"Stock 1","m":{"stock":"Stock 2","n":{"stock":"Stock 1"}}},{"stock":"Stock 2","m":{"stock":"Stock 1","n":{"stock":"Stock 2"}}}]}
            """,
            """
            A: 1, B: 1
            {"items":[{"stock":"Stock 2","m":{"stock":"Stock 1","n":{"stock":"Stock 2"}}},{"stock":"Stock 1","m":{"stock":"Stock 2","n":{"stock":"Stock 1"}}}]}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_KeepExcludedField_When_LaterLookupRequiresIt()
    {
        // arrange
        const string operation =
            """
            query ($a: Boolean!) {
              items {
                id @include(if: $a)
                x: banner @include(if: $a)
                y: code
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation,
            new Dictionary<string, object?> { ["a"] = false });

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 2, C: 1
            {"items":[{"y":"Code[Stock 1]"},{"y":"Code[Stock 2]"}]}
            """,
            """
            A: 1, B: 2, C: 1
            {"items":[{"y":"Code[Stock 2]"},{"y":"Code[Stock 1]"}]}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_AddFieldsToNestedObject_When_ConcreteFragmentSelectsMore()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                m: twin {
                  id
                }
                ... on Car {
                  m: twin {
                    stock
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 2, B: 2
            {"items":[{"id":"1","m":{"id":"2","stock":"Stock 2"}},{"id":"2","m":{"id":"1"}}]}
            """,
            """
            A: 2, B: 2
            {"items":[{"id":"2","m":{"id":"1"}},{"id":"1","m":{"id":"2","stock":"Stock 2"}}]}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_KeepNestedList_When_LookupTargetsListItems()
    {
        // arrange
        const string operation =
            """
            {
              items {
                stock
                twins {
                  stock
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 1, B: 1
            {"items":[{"stock":"Stock 1","twins":[{"stock":"Stock 1"},{"stock":"Stock 2"}]},{"stock":"Stock 2","twins":[{"stock":"Stock 1"},{"stock":"Stock 2"}]}]}
            """,
            """
            A: 1, B: 1
            {"items":[{"stock":"Stock 2","twins":[{"stock":"Stock 2"},{"stock":"Stock 1"}]},{"stock":"Stock 1","twins":[{"stock":"Stock 2"},{"stock":"Stock 1"}]}]}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_KeepNestedObject_When_ParentIsMutationResult()
    {
        // arrange
        const string operation =
            """
            mutation {
              createItem(id: "2") {
                x: label
                m: twin {
                  y: label
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 2, B: 3
            {"createItem":{"x":"Label[Owner 2]","m":{"y":"Label[Owner 1]"}}}
            """,
            """
            A: 2, B: 3
            {"createItem":{"x":"Label[Owner 2]","m":{"y":"Label[Owner 1]"}}}
            """
        ]);
    }

    [Fact]
    public async Task Upgrade_Should_NullNestedObject_When_NonNullFieldBelowItFails()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                x: label
                m: mate {
                  id
                  twins {
                    id
                    y: inspection
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 2, B: 3
            {"items":[{"id":"1","x":"Label[Owner 1]","m":null},{"id":"2","x":"Label[Owner 2]","m":null}]}[{"message":"The inspection failed.","path":["items",0,"m","twins",1,"y"]},{"message":"The inspection failed.","path":["items",1,"m","twins",1,"y"]}]
            """,
            """
            A: 2, B: 3
            {"items":[{"id":"2","x":"Label[Owner 2]","m":null},{"id":"1","x":"Label[Owner 1]","m":null}]}[{"message":"The inspection failed.","path":["items",0,"m","twins",0,"y"]},{"message":"The inspection failed.","path":["items",1,"m","twins",0,"y"]}]
            """
        ]);
    }

    /// <summary>
    /// Executes the operation once for each order in which the first request can receive the
    /// items. Every result holds the requests per source schema and the response.
    /// </summary>
    private async Task<List<string>> ExecuteInBothListOrdersAsync(
        string operation,
        IReadOnlyDictionary<string, object?>? variables = null)
    {
        var results = new List<string>();

        foreach (var reverseFirst in new[] { false, true })
        {
            using var serverA = CreateSourceSchema(
                "A",
                b => b.AddQueryType<A.Query>().AddType<A.Car>().AddType<A.Bike>());
            using var serverB = CreateSourceSchema(
                "B",
                b => b
                    .AddQueryType<B.Query>()
                    .AddMutationType<B.Mutation>()
                    .AddObjectType<B.Item>(d => d.Directive(InterfaceObject.Instance)),
                services => services.AddSingleton(new ListOrder(reverseFirst)));
            using var serverC = CreateSourceSchema(
                "C",
                b => b
                    .AddQueryType<C.Query>()
                    .AddObjectType<C.Item>(d => d.Directive(InterfaceObject.Instance)));

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("A", serverA),
                ("B", serverB),
                ("C", serverC)
            ]);

            using var client = GraphQLHttpClient.Create(gateway.CreateClient());

            using var result = await client.PostAsync(
                new OperationRequest(operation, variables: variables),
                new Uri("http://localhost:5000/graphql"),
                TestContext.Current.CancellationToken);

            using var response = await result.ReadAsResultAsync(TestContext.Current.CancellationToken);

            var requests = gateway.Interactions
                .OrderBy(t => t.Key, StringComparer.Ordinal)
                .Select(t => $"{t.Key}: {t.Value.Count}");

            results.Add($"{string.Join(", ", requests)}\n{response.Data}{response.Errors}");
        }

        return results;
    }

    public static class A
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public IItem GetItemById(string id) => id == "1" ? new Car(id) : new Bike(id);
        }

        [InterfaceType("Item")]
        [EntityKey("id")]
        public interface IItem
        {
            string Id { get; }

            string? OwnerName { get; }

            string? Stock { get; }
        }

        [EntityKey("id")]
        public sealed record Car(string Id) : IItem
        {
            public string? OwnerName => $"Owner {Id}";

            public string? Stock => $"Stock {Id}";
        }

        [EntityKey("id")]
        public sealed record Bike(string Id) : IItem
        {
            public string? OwnerName => $"Owner {Id}";

            public string? Stock => $"Stock {Id}";
        }
    }

    public static class B
    {
        public sealed class Query
        {
            public List<Item> GetItems([Service] ListOrder order)
                => order.Apply("items", [new Item("1"), new Item("2")]);

            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        public sealed class Mutation
        {
            public Item CreateItem(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public Item GetTwin() => new(Id == "1" ? "2" : "1");

            public Item? GetMate() => GetTwin();

            public List<Item> GetTwins([Service] ListOrder order)
                => order.Apply($"twins of {Id}", [new Item("1"), new Item("2")]);

            public string GetLabel([Require("ownerName")] string? name) => $"Label[{name}]";

            public string GetCode([Require("stock")] string? stock) => $"Code[{stock}]";

            public string GetInspection([Require("ownerName")] string? name)
                => Id == "2" ? throw new GraphQLException("The inspection failed.") : $"Inspection[{name}]";
        }
    }

    public static class C
    {
        public sealed class Query
        {
            [Lookup]
            [Internal]
            public Item GetItemById(string id) => new(id);
        }

        [EntityKey("id")]
        public sealed record Item(string Id)
        {
            public string GetBanner([Require("label")] string? label) => $"Banner[{label}]";
        }
    }

    /// <summary>
    /// Reverses every second list that is returned for the same field.
    /// </summary>
    public sealed class ListOrder(bool reverseFirst)
    {
        private readonly ConcurrentDictionary<string, int> _calls = [];

        public List<T> Apply<T>(string field, List<T> list)
        {
            var call = _calls.AddOrUpdate(field, 1, (_, count) => count + 1);

            if (call % 2 == 1 == reverseFirst)
            {
                list.Reverse();
            }

            return list;
        }
    }
}
