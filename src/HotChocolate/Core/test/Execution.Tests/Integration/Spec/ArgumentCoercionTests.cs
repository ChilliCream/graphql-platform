using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Execution.Integration.Spec;

public sealed class ArgumentCoercionTests
{
    [Fact]
    public async Task Pass_In_Null_To_NonNullArgument_With_DefaultValue()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    {
                      sayHello(name: null)
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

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
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    {
                      sayHello
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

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
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    query ($a: String!) {
                      sayHello(name: $a)
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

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
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    query ($a: String!) {
                      sayHello(name: $a)
                    }
                    """)
                .SetVariableValues(
                    """
                    {
                      "a": null
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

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
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    query ($a: String!) {
                      sayHello(name: $a)
                    }
                    """)
                .SetVariableValues(
                    """
                    {
                      "a": "Sydney"
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        result.ToJson().MatchSnapshot();
    }

    [Fact]
    public async Task ExecuteAsync_Should_Pass_Null_When_Omitted_Variable_Has_Null_Default()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .BuildRequestExecutorAsync(
                    cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    query ($value: Int = null) {
                      echo(value: $value)
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "echo": null
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Report_Path_Without_Locations_When_Inline_Input_Object_Literal_Has_Invalid_Leaf()
    {
        // arrange
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<Query>()
                .AddMutationType<Mutation>()
                .BuildRequestExecutorAsync(cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(
                    """
                    mutation {
                      updateUser(input: { avatar: "" })
                    }
                    """)
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The value is not a valid image data URL.",
                  "path": [
                    "updateUser"
                  ],
                  "extensions": {
                    "inputPath": [
                      "input",
                      "avatar"
                    ],
                    "coordinate": "UpdateUserInput.avatar",
                    "fieldType": "ImageDataUrl"
                  }
                }
              ],
              "data": null
            }
            """);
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
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 15 value nodes.",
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
        result.MatchInlineSnapshot(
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
        result.MatchInlineSnapshot(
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
        result.MatchInlineSnapshot(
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
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 0 value nodes.",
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
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 0 value nodes.",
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
        result.MatchInlineSnapshot(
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
        result.MatchInlineSnapshot(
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
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The repeated variable references of an argument exceed the maximum allowed number of 15 value nodes.",
                  "path": [
                    "shelves",
                    0,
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
        result.MatchInlineSnapshot(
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
        result.MatchSnapshot(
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
        result.MatchInlineSnapshot(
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
        public int? Echo(int? value = 5)
            => value;

        public string SayHello(string name = "Michael")
            => $"Hello {name}.";
    }

    public class Mutation
    {
        public string UpdateUser(UpdateUserInput input)
            => $"{input.Avatar} was updated!";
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

        var executor = await builder.BuildRequestExecutorAsync(
            cancellationToken: TestContext.Current.CancellationToken);

        var request =
            OperationRequestBuilder
                .New()
                .SetDocument(document)
                .SetVariableValues(variableValues)
                .Build();

        return await executor.ExecuteAsync(request, TestContext.Current.CancellationToken);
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
        public required string Name { get; init; }

        public required List<string> Tags { get; init; }
    }

    public class PairInput
    {
        public required List<ProductInput> Left { get; init; }

        public required List<ProductInput> Right { get; init; }
    }
}
