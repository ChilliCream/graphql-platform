using System.Globalization;
using HotChocolate.Execution;

namespace HotChocolate.Data.Filters;

public sealed class QueryableFilterVisitorListTests
    : IClassFixture<SchemaCache>
{
    private static readonly Foo[] s_fooEntities =
    [
        new()
        {
            FooNested = new[]
            {
                new FooNested { Bar = "a" },
                new FooNested { Bar = "a" },
                new FooNested { Bar = "a" }
            }
        },
        new()
        {
            FooNested = new[]
            {
                new FooNested { Bar = "c" },
                new FooNested { Bar = "a" },
                new FooNested { Bar = "a" }
            }
        },
        new()
        {
            FooNested = new[]
            {
                new FooNested { Bar = "a" },
                new FooNested { Bar = "d" },
                new FooNested { Bar = "b" }
            }
        },
        new()
        {
            FooNested = new[]
            {
                new FooNested { Bar = "c" },
                new FooNested { Bar = "d" },
                new FooNested { Bar = "b" }
            }
        },
        new()
        {
            FooNested = new[]
            {
                new FooNested { Bar = null },
                new FooNested { Bar = "d" },
                new FooNested { Bar = "b" }
            }
        }
    ];

    private static readonly FooRecursive[] s_fooRecursiveEntities =
    [
        CreateFooRecursive(depth: 0, maxDepth: 4),
        new() { Bar = "a" }
    ];

    private readonly SchemaCache _cache;

    public QueryableFilterVisitorListTests(SchemaCache cache)
    {
        _cache = cache;
    }

    [Fact]
    public async Task Create_ArraySomeObjectStringEqualWithNull_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Foo, FooFilterInput>(s_fooEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { fooNested: { some: {bar: { eq: \"a\"}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { fooNested: { some: {bar: { eq: \"d\"}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { fooNested: { some: {bar: { eq: null}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "a")
            .Add(res2, "d")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ArrayNoneObjectStringEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Foo, FooFilterInput>(s_fooEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { fooNested: { none: {bar: { eq: \"a\"}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { fooNested: { none: {bar: { eq: \"d\"}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { fooNested: { none: {bar: { eq: null}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "a")
            .Add(res2, "d")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ArrayAllObjectStringEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Foo, FooFilterInput>(s_fooEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument("{ root(where: { fooNested: { all: {bar: { eq: \"a\"}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument("{ root(where: { fooNested: { all: {bar: { eq: \"d\"}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument("{ root(where: { fooNested: { all: {bar: { eq: null}}}}){ fooNested {bar}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "a")
            .Add(res2, "d")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ArrayAnyObjectStringEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Foo, FooFilterInput>(s_fooEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { fooNested: { any: false}}){ fooNested {bar}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { fooNested: { any: true}}){ fooNested {bar}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { fooNested: { all: null}}){ fooNested {bar}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "false")
            .Add(res2, "true")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ApplyNoCondition_When_ElementFilterIsEmpty()
    {
        // arrange
        var tester = _cache.CreateSchema<Foo, FooFilterInput>(s_fooEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { fooNested: { some: { } } }) { fooNested { bar } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { fooNested: { all: { } } }) { fooNested { bar } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { fooNested: { none: { } } }) { fooNested { bar } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res4 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { fooNested: { some: { bar: { } } } }) "
                    + "{ fooNested { bar } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "some")
            .Add(res2, "all")
            .Add(res3, "none")
            .Add(res4, "some with empty field")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnData_When_ListOperationDepthIsAtDefaultMaxAllowed()
    {
        // arrange
        var tester = _cache.CreateSchema<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(CreateNestedSomeQuery(depth: 3))
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "root": [
                  {
                    "bar": "0"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Error_When_ListOperationDepthExceedsDefaultMaxAllowed()
    {
        // arrange
        var tester = _cache.CreateSchema<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(CreateNestedSomeQuery(depth: 4))
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The filter argument nests list operations 4 levels deep, which exceeds the maximum allowed depth of 3.",
                  "path": [
                    "root"
                  ],
                  "extensions": {
                    "code": "HC0147",
                    "listOperationDepth": 4,
                    "maxAllowedListOperationDepth": 3
                  }
                }
              ],
              "data": {
                "root": null
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Error_When_ListOperationDepthExceedsMaxAllowed()
    {
        // arrange
        var convention = new FilterConvention(
            x => x
                .AddDefaults()
                .BindRuntimeType<FooRecursive, FooRecursiveFilterInput>()
                .MaxAllowedListOperationDepth(1));
        var tester = _cache.CreateSchemaWithConvention<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities,
            convention);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                      root(
                        where: {
                          children: { all: { children: { none: { bar: { eq: "2" } } } } }
                        }
                      ) {
                        bar
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The filter argument nests list operations 2 levels deep, which exceeds the maximum allowed depth of 1.",
                  "path": [
                    "root"
                  ],
                  "extensions": {
                    "code": "HC0147",
                    "listOperationDepth": 2,
                    "maxAllowedListOperationDepth": 1
                  }
                }
              ],
              "data": {
                "root": null
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Error_When_ListOperationsNestedThroughOrExceedMaxAllowed()
    {
        // arrange
        var convention = new FilterConvention(
            x => x
                .AddDefaults()
                .BindRuntimeType<FooRecursive, FooRecursiveFilterInput>()
                .MaxAllowedListOperationDepth(1));
        var tester = _cache.CreateSchemaWithConvention<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities,
            convention);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                      root(
                        where: {
                          children: {
                            some: {
                              or: [
                                { bar: { eq: "a" } }
                                { children: { some: { bar: { eq: "2" } } } }
                              ]
                            }
                          }
                        }
                      ) {
                        bar
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The filter argument nests list operations 2 levels deep, which exceeds the maximum allowed depth of 1.",
                  "path": [
                    "root"
                  ],
                  "extensions": {
                    "code": "HC0147",
                    "listOperationDepth": 2,
                    "maxAllowedListOperationDepth": 1
                  }
                }
              ],
              "data": {
                "root": null
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnData_When_ListOperationsNestedThroughOrAreAtMaxAllowed()
    {
        // arrange
        var convention = new FilterConvention(
            x => x
                .AddDefaults()
                .BindRuntimeType<FooRecursive, FooRecursiveFilterInput>()
                .MaxAllowedListOperationDepth(2));
        var tester = _cache.CreateSchemaWithConvention<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities,
            convention);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                      root(
                        where: {
                          children: {
                            some: {
                              or: [
                                { bar: { eq: "a" } }
                                { children: { some: { bar: { eq: "2" } } } }
                              ]
                            }
                          }
                        }
                      ) {
                        bar
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "root": [
                  {
                    "bar": "0"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnData_When_ListOperationDepthLimitIsDisabled()
    {
        // arrange
        var convention = new FilterConvention(
            x => x
                .AddDefaults()
                .BindRuntimeType<FooRecursive, FooRecursiveFilterInput>()
                .MaxAllowedListOperationDepth(null));
        var tester = _cache.CreateSchemaWithConvention<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities,
            convention);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(CreateNestedSomeQuery(depth: 4))
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "root": [
                  {
                    "bar": "0"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_Error_When_ListOperationsInVariableExceedDefaultMaxAllowed()
    {
        // arrange
        var tester = _cache.CreateSchema<FooRecursive, FooRecursiveFilterInput>(
            s_fooRecursiveEntities);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    query Test($element: FooRecursiveFilterInput) {
                      root(where: { children: { some: $element } }) {
                        bar
                      }
                    }
                    """)
                .SetVariableValues(
                    """
                    {
                      "element": {
                        "children": {
                          "some": {
                            "children": {
                              "some": {
                                "children": { "some": { "bar": { "eq": "4" } } }
                              }
                            }
                          }
                        }
                      }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "errors": [
                {
                  "message": "The filter argument nests list operations 4 levels deep, which exceeds the maximum allowed depth of 3.",
                  "path": [
                    "root"
                  ],
                  "extensions": {
                    "code": "HC0147",
                    "listOperationDepth": 4,
                    "maxAllowedListOperationDepth": 3
                  }
                }
              ],
              "data": {
                "root": null
              }
            }
            """);
    }

    private static FooRecursive CreateFooRecursive(int depth, int maxDepth)
        => new()
        {
            Bar = depth.ToString(CultureInfo.InvariantCulture),
            Children = depth < maxDepth ? [CreateFooRecursive(depth + 1, maxDepth)] : null
        };

    private static string CreateNestedSomeQuery(int depth)
    {
        var where = $$"""{ bar: { eq: "{{depth}}" } }""";

        for (var i = 0; i < depth; i++)
        {
            where = $$"""{ children: { some: {{where}} } }""";
        }

        return $$"""{ root(where: {{where}}) { bar } }""";
    }

    public class Foo
    {
        public int Id { get; set; }

        public IEnumerable<FooNested?>? FooNested { get; set; }
    }

    public class FooRecursive
    {
        public string? Bar { get; set; }

        public IEnumerable<FooRecursive?>? Children { get; set; }
    }

    public class FooSimple
    {
        public IEnumerable<string?>? Bar { get; set; }
    }

    public class FooNested
    {
        public int Id { get; set; }

        public string? Bar { get; set; }
    }

    public class FooFilterInput : FilterInputType<Foo>
    {
        protected override void Configure(IFilterInputTypeDescriptor<Foo> descriptor)
        {
            descriptor.Field(t => t.FooNested);
        }
    }

    public class FooRecursiveFilterInput : FilterInputType<FooRecursive>;

    public class FooSimpleFilterInput : FilterInputType<FooSimple>
    {
        protected override void Configure(IFilterInputTypeDescriptor<FooSimple> descriptor)
        {
            descriptor.Field(t => t.Bar);
        }
    }
}
