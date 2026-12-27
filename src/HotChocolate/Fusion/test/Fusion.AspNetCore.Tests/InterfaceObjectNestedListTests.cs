using HotChocolate.Transport;
using HotChocolate.Transport.Http;
using HotChocolate.Types;
using HotChocolate.Types.Composite;
using Microsoft.Extensions.DependencyInjection;
using ListOrder = HotChocolate.Fusion.InterfaceObjectUpgradeTests.ListOrder;

namespace HotChocolate.Fusion;

public sealed class InterfaceObjectNestedListTests : FusionTestBase
{
    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_ConcreteFragmentSelectsMoreFields()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twins {
                  id
                }
                ... on Car {
                  twins {
                    title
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
            A: 1, B: 2
            {"items":[{"id":"1","twins":[{"id":"1","title":"Title 1"},{"id":"2","title":"Title 2"}]},{"id":"2","twins":[{"id":"1"},{"id":"2"}]}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","twins":[{"id":"2"},{"id":"1"}]},{"id":"1","twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}]}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepNestedObjectOfEachItem_When_ConcreteFragmentSelectsMoreFields()
    {
        // arrange
        const string operation =
            """
            {
              items {
                stock
                twins {
                  stock
                  m: twin {
                    id
                  }
                }
                ... on Car {
                  twins {
                    m: twin {
                      stock
                    }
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
            {"items":[{"stock":"Stock 1","twins":[{"stock":"Stock 1","m":{"id":"2","stock":"Stock 2"}},{"stock":"Stock 2","m":{"id":"1","stock":"Stock 1"}}]},{"stock":"Stock 2","twins":[{"stock":"Stock 1","m":{"id":"2"}},{"stock":"Stock 2","m":{"id":"1"}}]}]}
            """,
            """
            A: 2, B: 2
            {"items":[{"stock":"Stock 2","twins":[{"stock":"Stock 2","m":{"id":"1"}},{"stock":"Stock 1","m":{"id":"2"}}]},{"stock":"Stock 1","twins":[{"stock":"Stock 2","m":{"id":"1","stock":"Stock 1"}},{"stock":"Stock 1","m":{"id":"2","stock":"Stock 2"}}]}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_ParentIsMutationResult()
    {
        // arrange
        const string operation =
            """
            mutation {
              createItem(id: "2") {
                stock
                twins {
                  stock
                }
                ... on Bike {
                  twins {
                    x: label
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
            {"createItem":{"stock":"Stock 2","twins":[{"stock":"Stock 1","x":"Label[Owner 1]"},{"stock":"Stock 2","x":"Label[Owner 2]"}]}}
            """,
            """
            A: 2, B: 3
            {"createItem":{"stock":"Stock 2","twins":[{"stock":"Stock 2","x":"Label[Owner 2]"},{"stock":"Stock 1","x":"Label[Owner 1]"}]}}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_ListIsTwoLevelsDeep()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twins {
                  id
                  twins {
                    id
                  }
                }
                ... on Car {
                  twins {
                    twins {
                      title
                    }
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
            A: 1, B: 2
            {"items":[{"id":"1","twins":[{"id":"1","twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}]},{"id":"2","twins":[{"id":"1","title":"Title 1"},{"id":"2","title":"Title 2"}]}]},{"id":"2","twins":[{"id":"2","twins":[{"id":"1"},{"id":"2"}]},{"id":"1","twins":[{"id":"1"},{"id":"2"}]}]}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","twins":[{"id":"2","twins":[{"id":"1"},{"id":"2"}]},{"id":"1","twins":[{"id":"2"},{"id":"1"}]}]},{"id":"1","twins":[{"id":"1","twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}]},{"id":"2","twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}]}]}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_ListIsBelowObject()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                m: twin {
                  twins {
                    id
                  }
                }
                ... on Car {
                  m: twin {
                    twins {
                      title
                    }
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
            A: 1, B: 2
            {"items":[{"id":"1","m":{"twins":[{"id":"1","title":"Title 1"},{"id":"2","title":"Title 2"}]}},{"id":"2","m":{"twins":[{"id":"1"},{"id":"2"}]}}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","m":{"twins":[{"id":"2"},{"id":"1"}]}},{"id":"1","m":{"twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}]}}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_FragmentSelectsFieldNextToList()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twins {
                  id
                }
                ... on Car {
                  title
                  twins {
                    title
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
            A: 1, B: 2
            {"items":[{"id":"1","twins":[{"id":"1","title":"Title 1"},{"id":"2","title":"Title 2"}],"title":"Title 1"},{"id":"2","twins":[{"id":"1"},{"id":"2"}]}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","twins":[{"id":"2"},{"id":"1"}]},{"id":"1","twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}],"title":"Title 1"}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_ListWithoutLookupIsBelowIt()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twins {
                  id
                  parts {
                    id
                  }
                }
                ... on Car {
                  twins {
                    title
                    parts {
                      name
                    }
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
            A: 1, B: 2
            {"items":[{"id":"1","twins":[{"id":"1","parts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}],"title":"Title 1"},{"id":"2","parts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}],"title":"Title 2"}]},{"id":"2","twins":[{"id":"1","parts":[{"id":"1"},{"id":"2"}]},{"id":"2","parts":[{"id":"1"},{"id":"2"}]}]}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","twins":[{"id":"2","parts":[{"id":"1"},{"id":"2"}]},{"id":"1","parts":[{"id":"1"},{"id":"2"}]}]},{"id":"1","twins":[{"id":"2","parts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}],"title":"Title 2"},{"id":"1","parts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}],"title":"Title 1"}]}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_ReadListAgain_When_ItemsHaveNoLookup()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                parts {
                  id
                }
                ... on Car {
                  parts {
                    id
                    name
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
            A: 1, B: 2
            {"items":[{"id":"1","parts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}]},{"id":"2","parts":[{"id":"1"},{"id":"2"}]}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","parts":[{"id":"1"},{"id":"2"}]},{"id":"1","parts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}]}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepFieldsOfEachItem_When_ItemsHaveNoLookupAndOrderChanges()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                reorderedParts {
                  id
                }
                ... on Car {
                  reorderedParts {
                    name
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
            A: 1, B: 2
            {"items":[{"id":"1","reorderedParts":[{"id":"2","name":"Part 2"},{"id":"1","name":"Part 1"}]},{"id":"2","reorderedParts":[{"id":"1"},{"id":"2"}]}]}
            """,
            """
            A: 1, B: 2
            {"items":[{"id":"2","reorderedParts":[{"id":"2"},{"id":"1"}]},{"id":"1","reorderedParts":[{"id":"1","name":"Part 1"},{"id":"2","name":"Part 2"}]}]}
            """
        ]);
    }

    [Fact]
    public async Task NestedList_Should_KeepData_When_SourceSchemaOfSplitFieldIsOffline()
    {
        // arrange
        const string operation =
            """
            {
              items {
                id
                twins {
                  id
                  title
                }
                ... on Car {
                  twin {
                    label
                  }
                  twins {
                    title
                    stock
                    rating
                  }
                }
              }
            }
            """;

        // act
        var results = await ExecuteInBothListOrdersAsync(operation, isRatingOffline: true);

        // assert
        results.MatchInlineSnapshots(
        [
            """
            A: 3, B: 3, C: 1
            {"items":[{"id":"1","twins":[{"id":"1","title":"Title 1","stock":"Stock 1","rating":null},{"id":"2","title":"Title 2","stock":"Stock 2","rating":null}],"twin":{"label":"Label[Owner 2]"}},{"id":"2","twins":[{"id":"1","title":"Title 1"},{"id":"2","title":"Title 2"}]}]}[{"message":"Unexpected Execution Error","path":["items",0,"twins",0,"rating"]},{"message":"Unexpected Execution Error","path":["items",0,"twins",1,"rating"]}]
            """,
            """
            A: 3, B: 3, C: 1
            {"items":[{"id":"2","twins":[{"id":"2","title":"Title 2"},{"id":"1","title":"Title 1"}]},{"id":"1","twins":[{"id":"2","title":"Title 2","stock":"Stock 2","rating":null},{"id":"1","title":"Title 1","stock":"Stock 1","rating":null}],"twin":{"label":"Label[Owner 2]"}}]}[{"message":"Unexpected Execution Error","path":["items",1,"twins",0,"rating"]},{"message":"Unexpected Execution Error","path":["items",1,"twins",1,"rating"]}]
            """
        ]);
    }

    /// <summary>
    /// Executes the operation once for each order in which the first request can receive the
    /// items. Every result holds the requests per source schema and the response.
    /// </summary>
    private async Task<List<string>> ExecuteInBothListOrdersAsync(
        string operation,
        bool isRatingOffline = false)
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
                    .AddObjectType<C.Item>(d => d.Directive(InterfaceObject.Instance)),
                isOffline: isRatingOffline);

            using var gateway = await CreateCompositeSchemaAsync(
            [
                ("A", serverA),
                ("B", serverB),
                ("C", serverC)
            ]);

            using var client = GraphQLHttpClient.Create(gateway.CreateClient());

            using var result = await client.PostAsync(
                new OperationRequest(operation),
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
            public string Title => $"Title {Id}";

            public Item GetTwin() => new(Id == "1" ? "2" : "1");

            public List<Item> GetTwins([Service] ListOrder order)
                => order.Apply($"twins of {Id}", [new Item("1"), new Item("2")]);

            // Returned in a stable order, because a list whose items have no lookup is still read a second time.
            public List<Part> GetParts() => [new Part("1"), new Part("2")];

            public List<Part> GetReorderedParts([Service] ListOrder order)
                => order.Apply($"parts of {Id}", [new Part("1"), new Part("2")]);

            public string GetLabel([Require("ownerName")] string? name) => $"Label[{name}]";
        }

        public sealed record Part(string Id)
        {
            public string Name => $"Part {Id}";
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
            public string? Rating => $"Rating {Id}";
        }
    }
}
