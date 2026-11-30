using Microsoft.Extensions.DependencyInjection;
using Snapshooter.Xunit;
using SnapshotExtensions = CookieCrumble.SnapshotExtensions;

#nullable enable

namespace HotChocolate.Execution.Integration.Spec;

public class ArgumentCoercionTests
{
    [Fact]
    public async Task Pass_In_Null_To_NonNullArgument_With_DefaultValue()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync("{ sayHello(name: null) }");

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Pass_In_Nothing_To_NonNullArgument_With_DefaultValue()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync("{ sayHello }");

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Pass_In_Nothing_To_NonNullArgument_With_DefaultValue_By_Variable()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync();

        // act
        var result = await executor.ExecuteAsync(
            "query ($a: String!) { sayHello(name: $a) }");

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Pass_In_Null_To_NonNullArgument_With_DefaultValue_By_Variable()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync();

        var variables = new Dictionary<string, object?> { { "a", null }, };

        // act
        var result = await executor.ExecuteAsync(
            "query ($a: String!) { sayHello(name: $a) }",
            variables);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Pass_In_Sydney_To_NonNullArgument_With_DefaultValue_By_Variable()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync();

        var variables = new Dictionary<string, object?> { { "a", "Sydney" }, };

        // act
        var result = await executor.ExecuteAsync(
            "query ($a: String!) { sayHello(name: $a) }",
            variables);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task Coerce_Should_ReturnFieldError_When_RepeatedVariableNodesExceedLimit()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              countTags(products: [$p $p $p])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes: 15);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 15 value nodes.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 3
                    }
                  ],
                  "path": [
                    "countTags"
                  ],
                  "extensions": {
                    "code": "HC0144"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_ReturnEveryCopy_When_RepeatedVariableNodesReachLimit()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              countTags(products: [$p $p $p])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes: 16);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "countTags": 15
              }
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_NotCharge_When_ArgumentReferencesDifferentVariables()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!, $q: ProductInput!) {
              countTags(products: [$p $q])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct(), ["q"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "countTags": 10
              }
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_NotCharge_When_ScalarVariableIsRepeated()
    {
        // arrange
        const string document =
            """
            query ($n: String!) {
              countNames(names: [$n $n $n $n])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["n"] = "a" },
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "countNames": 4
              }
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_ReturnFieldError_When_InputFieldsRepeatListVariable()
    {
        // arrange
        const string document =
            """
            query ($t: [String!]!) {
              countTags(products: [{ name: "x", tags: $t } { name: "y", tags: $t }])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["t"] = new List<object?> { "a", "b" } },
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 0 value nodes.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 3
                    }
                  ],
                  "path": [
                    "countTags"
                  ],
                  "extensions": {
                    "code": "HC0144"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_ReturnFieldError_When_ListOfListsRepeatsVariable()
    {
        // arrange
        const string document =
            """
            query ($a: [Int!]!) {
              countGroups(groups: [$a $a])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["a"] = new List<object?> { 1, 2 } },
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 0 value nodes.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 3
                    }
                  ],
                  "path": [
                    "countGroups"
                  ],
                  "extensions": {
                    "code": "HC0144"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_ReturnData_When_DefaultLimitAndValueIsRepeatedOnce()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              countTags(products: [$p $p])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct(tagCount: 10_001) });

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "countTags": 20002
              }
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_NotCharge_When_VariableIsReferencedOnceInEachArgument()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              countBoth(first: [$p], second: [$p])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "countBoth": 10
              }
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_PropagateFieldError_When_FieldBelowListExceedsLimit()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              shelves {
                countTags(products: [$p $p $p])
              }
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes: 15);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "errors": [
                {
                  "message": "Cannot return null for non-nullable field.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 3
                    }
                  ],
                  "path": [
                    "shelves"
                  ],
                  "extensions": {
                    "code": "HC0018"
                  }
                },
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 15 value nodes.",
                  "extensions": {
                    "code": "HC0144"
                  }
                }
              ],
              "data": null
            }
            """);
    }

    [Fact]
    public async Task Coerce_Should_BudgetEachCoercion_When_FieldBelowListRepeatsVariable()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              shelves {
                countTags(products: [$p $p $p])
              }
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes: 16);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "shelves": [
                  {
                    "countTags": 15
                  },
                  {
                    "countTags": 15
                  },
                  {
                    "countTags": 15
                  }
                ]
              }
            }
            """);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(8)]
    public async Task Coerce_Should_ChargeSecondInputField_When_VariableIsReferencedInTwoInputFields(
        int maxAllowedRepeatedVariableNodes)
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput!) {
              countPair(pair: { left: [$p] right: [$p] })
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = CreateProduct() },
            maxAllowedRepeatedVariableNodes);

        // assert
        SnapshotExtensions.MatchSnapshot(
            result,
            postFix: maxAllowedRepeatedVariableNodes.ToString(),
            extension: ".json");
    }

    [Fact]
    public async Task Coerce_Should_NotCharge_When_RepeatedVariableIsNull()
    {
        // arrange
        const string document =
            """
            query ($p: ProductInput) {
              countNullable(products: [$p $p $p])
            }
            """;

        // act
        var result = await ExecuteRepeatedAsync(
            document,
            new Dictionary<string, object?> { ["p"] = null },
            maxAllowedRepeatedVariableNodes: 0);

        // assert
        SnapshotExtensions.MatchInlineSnapshot(
            result,
            """
            {
              "data": {
                "countNullable": 0
              }
            }
            """);
    }

    public class Query
    {
        public string SayHello(string name = "Michael") => $"Hello {name}.";
    }

    private static async Task<IExecutionResult> ExecuteRepeatedAsync(
        string document,
        Dictionary<string, object?> variableValues,
        int? maxAllowedRepeatedVariableNodes = null)
    {
        var builder =
            new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<RepeatedQuery>();

        if (maxAllowedRepeatedVariableNodes is { } limit)
        {
            builder.ModifyRequestOptions(o => o.MaxAllowedRepeatedVariableNodes = limit);
        }

        var executor = await builder.BuildRequestExecutorAsync();

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(document)
                .SetVariableValues(variableValues)
                .Build();

        return await executor.ExecuteAsync(request);
    }

    private static Dictionary<string, object?> CreateProduct(int tagCount = 5)
        => new()
        {
            ["name"] = "x",
            ["tags"] = Enumerable.Range(0, tagCount).Select(i => (object?)$"t{i}").ToList()
        };

    public class RepeatedQuery
    {
        public int CountTags(List<ProductInput> products)
            => products.Sum(t => t.Tags.Count);

        public int CountNullable(List<ProductInput?> products)
            => products.Count(t => t is not null);

        public int CountGroups(List<List<int>> groups)
            => groups.Count;

        public int CountNames(List<string> names)
            => names.Count;

        public int CountBoth(List<ProductInput> first, List<ProductInput> second)
            => first.Sum(t => t.Tags.Count) + second.Sum(t => t.Tags.Count);

        public int CountPair(PairInput pair)
            => pair.Left.Count + pair.Right.Count;

        public List<Shelf> GetShelves()
            => [new Shelf(), new Shelf(), new Shelf()];
    }

    public class Shelf
    {
        public int CountTags(List<ProductInput> products)
            => products.Sum(t => t.Tags.Count);
    }

    public class ProductInput
    {
        public string Name { get; init; } = default!;

        public List<string> Tags { get; init; } = default!;
    }

    public class PairInput
    {
        public List<ProductInput> Left { get; init; } = default!;

        public List<ProductInput> Right { get; init; } = default!;
    }
}
