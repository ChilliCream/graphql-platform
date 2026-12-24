using HotChocolate.CostAnalysis.Types;
using HotChocolate.Execution;
using HotChocolate.Execution.Instrumentation;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.CostAnalysis;

public sealed class SlicingArgumentsTests
{
    [Fact]
    public async Task SlicingArguments_Non_Specified()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = true)
                .ExecuteRequestAsync(
                    """
                    {
                        foos {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Exactly one slicing argument must be defined.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 5
                    }
                  ],
                  "path": [
                    "foos"
                  ],
                  "extensions": {
                    "code": "HC0082"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_Set_To_Null()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = true)
                .ExecuteRequestAsync(
                    """
                    {
                        foos(first: null) {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Exactly one slicing argument must be defined.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 5
                    }
                  ],
                  "path": [
                    "foos"
                  ],
                  "extensions": {
                    "code": "HC0082"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_Set_First_To_Null_And_Last_To_Null()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = true)
                .ExecuteRequestAsync(
                    """
                    {
                        foos(first: null last: null) {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Exactly one slicing argument must be defined.",
                  "locations": [
                    {
                      "line": 2,
                      "column": 5
                    }
                  ],
                  "path": [
                    "foos"
                  ],
                  "extensions": {
                    "code": "HC0082"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_First_Is_Null_And_Last_Is_1()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    {
                        foos(first: null, last: 1) {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "foos": {
                  "nodes": [
                    100
                  ]
                }
              }
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_First_Is_1_And_Last_Is_Null()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    {
                        foos(first: 1, last: null) {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "foos": {
                  "nodes": [
                    1
                  ]
                }
              }
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_First_Is_Variable_And_Last_Is_Null()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query($first: Int = 1) {
                        foos(first: $first, last: null) {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "foos": {
                  "nodes": [
                    1
                  ]
                }
              }
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_First_Is_Variable_And_Last_Is_Variable()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ExecuteRequestAsync(
                    """
                    query($first: Int = 1, $last: Int = null) {
                        foos(first: $first, last: $last) {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "foos": {
                  "nodes": [
                    1
                  ]
                }
              }
            }
            """);
    }

    [Fact]
    public async Task SlicingArgumentDefaultValue_Inferred_From_DefaultPageSize()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query2>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SlicingArgumentDefaultValue_ListSizeAttribute_HasPrecedenceOver_DefaultPageSize()
    {
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query3>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        schema.MatchSnapshot();
    }

    [Fact]
    public async Task SlicingArgumentDefaultValue_Should_BeCappedAtMaxPageSize_When_DefaultPageSizeExceedsMaxPageSize()
    {
        // arrange
        var schema =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query4>()
                .BuildSchemaAsync(cancellationToken: TestContext.Current.CancellationToken);

        // act
        var directives =
            schema.QueryType.Fields
                .Where(f => !f.IsIntrospectionField)
                .Select(f => $"{f.Name}: {f.Directives.FirstOrDefault("listSize")}");

        // assert
        directives.MatchInlineSnapshots(
        [
            """
            cursor: @listSize(
              assumedSize: 1000
              slicingArguments: ["first", "last"]
              slicingArgumentDefaultValue: 1000
              sizedFields: ["edges", "nodes"]
              requireOneSlicingArgument: false
            )
            """,
            """
            offset: @listSize(
              assumedSize: 1000
              slicingArguments: ["take"]
              slicingArgumentDefaultValue: 1000
              sizedFields: ["items"]
              requireOneSlicingArgument: false
            )
            """
        ]);
    }

    [Fact]
    public async Task SlicingArguments_Reported_When_FieldIsReachedThroughRepeatedFragment()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<Query>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = true)
                .ExecuteRequestAsync(
                    """
                    {
                        ...F
                        ...F
                    }

                    fragment F on Query {
                        foos {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Exactly one slicing argument must be defined.",
                  "locations": [
                    {
                      "line": 7,
                      "column": 5
                    }
                  ],
                  "path": [
                    "foos"
                  ],
                  "extensions": {
                    "code": "HC0082"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_Reported_When_AliasedFieldsSelectSameField()
    {
        var result =
            await new ServiceCollection()
                .AddGraphQLServer()
                .AddQueryType<NestedQuery>()
                .ModifyPagingOptions(o => o.RequirePagingBoundaries = true)
                .ExecuteRequestAsync(
                    """
                    {
                        a: nested {
                            foos(first: 1) {
                                nodes
                            }
                        }
                        b: nested {
                            ...F
                        }
                    }

                    fragment F on NestedQuery {
                        foos {
                            nodes
                        }
                    }
                    """,
                    cancellationToken: TestContext.Current.CancellationToken);

        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "Exactly one slicing argument must be defined.",
                  "locations": [
                    {
                      "line": 13,
                      "column": 5
                    }
                  ],
                  "path": [
                    "nested",
                    "foos"
                  ],
                  "extensions": {
                    "code": "HC0082"
                  }
                }
              ]
            }
            """);
    }

    [Fact]
    public async Task SlicingArguments_ValidationAllocatesLittle_When_OperationIsDeeplyNested()
    {
        // arrange
        var cancellationToken = TestContext.Current.CancellationToken;
        var listener = new AllocationListener();
        var executor =
            await new ServiceCollection()
                .AddGraphQL()
                .AddQueryType<NestedQuery>()
                .AddCostAnalyzer()
                .AddDiagnosticEventListener(_ => listener)
                .BuildRequestExecutorAsync(cancellationToken: cancellationToken);

        var fields = string.Concat(
            Enumerable.Range(0, 1_900).Select(static i => $"name{i}: name "));
        var selections =
            string.Concat(Enumerable.Repeat("nested { ", 100))
            + fields
            + string.Concat(Enumerable.Repeat("} ", 100));

        var request =
            OperationRequestBuilder.New()
                .SetDocument($"{{ {selections} }}")
                .ValidateCost()
                .Build();

        // act
        var result = await executor.ExecuteAsync(request, cancellationToken);

        // assert
        Assert.Empty(result.ExpectOperationResult().Errors);
        Assert.True(
            listener.AllocatedBytes < 20_000_000,
            $"Allocated {listener.AllocatedBytes:N0} bytes.");
    }

    public class NestedQuery
    {
        public string GetName() => "name";

        public NestedQuery GetNested() => this;

        [UsePaging]
        public IEnumerable<int> GetFoos() => Enumerable.Range(1, 100);
    }

    public class Query
    {
        [UsePaging]
        public IEnumerable<int> GetFoos() => Enumerable.Range(1, 100);
    }

    public class Query2
    {
        [UsePaging(DefaultPageSize = 42)]
        public IEnumerable<int> GetFoos() => Enumerable.Range(1, 100);
    }

    public class Query3
    {
        [UsePaging(DefaultPageSize = 42)]
        [ListSize(
            AssumedSize = 10,
            SlicingArguments = ["first", "last"],
            SizedFields = ["edges", "nodes"],
            RequireOneSlicingArgument = false,
            SlicingArgumentDefaultValue = 999)]
        public IEnumerable<int> GetFoos() => Enumerable.Range(1, 100);
    }

    public class Query4
    {
        [UsePaging(DefaultPageSize = int.MaxValue, MaxPageSize = 1000)]
        public IEnumerable<int> GetCursor() => Enumerable.Range(1, 100);

        [UseOffsetPaging(DefaultPageSize = int.MaxValue, MaxPageSize = 1000)]
        public IEnumerable<int> GetOffset() => Enumerable.Range(1, 100);
    }

    private sealed class AllocationListener : ExecutionDiagnosticEventListener
    {
        public long AllocatedBytes { get; private set; }

        public override IDisposable AnalyzeOperationCost(RequestContext context)
            => new Scope(this);

        private sealed class Scope(AllocationListener listener) : IDisposable
        {
            private readonly long _start = GC.GetAllocatedBytesForCurrentThread();

            public void Dispose()
                => listener.AllocatedBytes = GC.GetAllocatedBytesForCurrentThread() - _start;
        }
    }
}
