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
    public async Task ExecuteAsync_Should_ReadEachElementOncePerParent_When_ListOperationsAreNested()
    {
        // arrange
        // every node is a child of the 3 others
        const int parents = 3;
        var nodes = CreateNodes();
        var tester = _cache.CreateSchema<CountingNode, CountingNodeFilterInput>(nodes);

        // act
        var result = await tester.ExecuteAsync(
            """
            {
              root(
                where: {
                  children: {
                    some: { children: { some: { children: { some: { name: { eq: "x" } } } } } }
                  }
                }
              ) {
                name
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "root": []
              }
            }
            """);
        Assert.All(nodes, node => Assert.Equal(parents, node.NameReads));
    }

    [Fact]
    public async Task ExecuteAsync_Should_ReturnMatchingRows_When_RowsShareListElements()
    {
        // arrange
        // a and b share the child c, whose child d matches
        CountingNode a = new("a");
        CountingNode b = new("b");
        CountingNode c = new("c");
        CountingNode d = new("d");
        a.Children = [b, c];
        b.Children = [c];
        c.Children = [d];
        var tester = _cache.CreateSchema<CountingNode, CountingNodeFilterInput>([a, b, c, d]);

        // act
        var result = await tester.ExecuteAsync(
            """
            {
              root(where: { children: { some: { children: { some: { name: { eq: "d" } } } } } }) {
                name
              }
            }
            """,
            TestContext.Current.CancellationToken);

        // assert
        result.MatchInlineSnapshot(
            """
            {
              "data": {
                "root": [
                  {
                    "name": "a"
                  },
                  {
                    "name": "b"
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task ExecuteAsync_Should_StopReadingRows_When_RequestIsCanceled()
    {
        // arrange
        const int childrenOfFirstRow = 3;
        using var cts = new CancellationTokenSource();
        var nodes = CreateNodes();
        nodes[1].OnNameRead = cts.Cancel;
        var tester = _cache.CreateSchema<CountingNode, CountingNodeFilterInput>(nodes);

        // act
        await tester.ExecuteAsync(
            """{ root(where: { children: { some: { name: { eq: "x" } } } }) { name } }""",
            cts.Token);

        // assert
        Assert.Equal(childrenOfFirstRow, nodes.Sum(node => node.NameReads));
    }

    [Fact]
    public async Task ExecuteAsync_Should_StopReadingListElements_When_RequestIsCanceled()
    {
        // arrange
        const int childrenOfFirstElement = 3;
        using var cts = new CancellationTokenSource();
        var nodes = CreateNodes();
        nodes[0].OnNameRead = cts.Cancel;
        var tester = _cache.CreateSchema<CountingNode, CountingNodeFilterInput>(nodes);

        // act
        await tester.ExecuteAsync(
            """
            {
              root(where: { children: { some: { children: { some: { name: { eq: "x" } } } } } }) {
                name
              }
            }
            """,
            cts.Token);

        // assert
        Assert.Equal(childrenOfFirstElement, nodes.Sum(node => node.NameReads));
    }

    private static CountingNode[] CreateNodes()
    {
        CountingNode[] nodes = [new("a"), new("b"), new("c"), new("d")];

        foreach (var node in nodes)
        {
            node.Children = [.. nodes.Where(other => other != node)];
        }

        return nodes;
    }

    public class Foo
    {
        public int Id { get; set; }

        public IEnumerable<FooNested?>? FooNested { get; set; }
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

    public class CountingNode(string name)
    {
        public string Name
        {
            get
            {
                NameReads++;
                OnNameRead?.Invoke();
                return name;
            }
        }

        public List<CountingNode> Children { get; set; } = [];

        [GraphQLIgnore]
        public int NameReads { get; private set; }

        [GraphQLIgnore]
        public Action? OnNameRead { get; set; }
    }

    public class CountingNodeFilterInput : FilterInputType<CountingNode>;

    public class FooFilterInput : FilterInputType<Foo>
    {
        protected override void Configure(IFilterInputTypeDescriptor<Foo> descriptor)
        {
            descriptor.Field(t => t.FooNested);
        }
    }

    public class FooSimpleFilterInput : FilterInputType<FooSimple>
    {
        protected override void Configure(IFilterInputTypeDescriptor<FooSimple> descriptor)
        {
            descriptor.Field(t => t.Bar);
        }
    }
}
