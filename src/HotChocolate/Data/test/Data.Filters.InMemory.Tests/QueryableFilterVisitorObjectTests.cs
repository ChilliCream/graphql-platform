using HotChocolate.Execution;

namespace HotChocolate.Data.Filters.Expressions;

public sealed class QueryableFilterVisitorObjectTests : IClassFixture<SchemaCache>
{
    private static readonly Bar[] s_barEntities =
    [
        new()
        {
            Foo = new Foo
            {
                BarShort = 12,
                BarBool = true,
                BarEnum = BarEnum.BAR,
                BarString = "testatest",
                ObjectArray =
                [
                    new()
                    {
                        Foo = new Foo
                        {
                            BarShort = 12,
                            BarString = "a"
                        }
                    }
                ]
            }
        },
        new()
        {
            Foo = new Foo
            {
                BarShort = 14,
                BarBool = true,
                BarEnum = BarEnum.BAZ,
                BarString = "testbtest",
                ObjectArray =
                [
                    new()
                    {
                        Foo = new Foo
                        {
                            BarShort = 14,
                            BarString = "d"
                        }
                    }
                ]
            }
        },
        new()
        {
            Foo = new Foo
            {
                BarShort = 13,
                BarBool = false,
                BarEnum = BarEnum.FOO,
                BarString = "testctest",
                ObjectArray = null
            }
        }
    ];

    private static readonly BarNullable[] s_barNullableEntities =
    [
        new()
        {
            Foo = new FooNullable
            {
                BarShort = 12,
                BarBool = true,
                BarEnum = BarEnum.BAR,
                BarString = "testatest",
                ObjectArray =
                [
                    new()
                    {
                        Foo = new FooNullable
                        {
                            BarShort = 12
                        }
                    }
                ]
            }
        },
        new()
        {
            Foo = new FooNullable
            {
                BarShort = null,
                BarBool = null,
                BarEnum = BarEnum.BAZ,
                BarString = "testbtest",
                ObjectArray =
                [
                    new()
                    {
                        Foo = new FooNullable
                        {
                            BarShort = null
                        }
                    }
                ]
            }
        },
        new()
        {
            Foo = new FooNullable
            {
                BarShort = 14,
                BarBool = false,
                BarEnum = BarEnum.QUX,
                BarString = "testctest",
                ObjectArray =
                [
                    new()
                    {
                        Foo = new FooNullable
                        {
                            BarShort = 14
                        }
                    }
                ]
            }
        },
        new()
        {
            Foo = new FooNullable
            {
                BarShort = 13,
                BarBool = false,
                BarEnum = BarEnum.FOO,
                BarString = "testdtest",
                ObjectArray = null
            }
        },
        new()
        {
            Foo = null
        }
    ];

    private readonly SchemaCache _cache;

    public QueryableFilterVisitorObjectTests(SchemaCache cache)
    {
        _cache = cache;
    }

    [Fact]
    public async Task Create_ObjectShortEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { eq: 12}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { eq: 13}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { eq: null}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "12")
            .Add(res2, "13")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectShortIn_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barShort: { in: [12, 13]}}}) "
                    + "{ foo{ barShort}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barShort: { in: [13, 14]}}}) "
                    + "{ foo{ barShort}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barShort: { in: [null, 14]}}}) "
                    + "{ foo{ barShort}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "12and13")
            .Add(res2, "13and14")
            .Add(res3, "nullAnd14")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectNullableShortEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { eq: 12}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { eq: 13}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { eq: null}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "12")
            .Add(res2, "13")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectNullableShortIn_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { in: [12, 13]}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { in: [13, 14]}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barShort: { in: [13, null]}}}) "
                + "{ foo{ barShort}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "12and13")
            .Add(res2, "13and14")
            .Add(res3, "13andNull")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectBooleanEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barBool: { eq: true}}}) "
                + "{ foo{ barBool}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barBool: { eq: false}}}) "
                + "{ foo{ barBool}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "true")
            .Add(res2, "false")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectNullableBooleanEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barBool: { eq: true}}}) "
                + "{ foo{ barBool}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barBool: { eq: false}}}) "
                + "{ foo{ barBool}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barBool: { eq: null}}}) "
                + "{ foo{ barBool}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "true")
            .Add(res2, "false")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectEnumEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { eq: BAR}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { eq: FOO}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { eq: null}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "BAR")
            .Add(res2, "FOO")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectEnumIn_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { in: [BAR FOO]}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { in: [FOO]}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { in: [null FOO]}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "BarAndFoo")
            .Add(res2, "FOO")
            .Add(res3, "nullAndFoo")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectNullableEnumEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { eq: BAR}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { eq: FOO}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { eq: null}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "BAR")
            .Add(res2, "FOO")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectNullableEnumIn_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { in: [BAR FOO]}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
            .SetDocument(
                "{ root(where: { foo: { barEnum: { in: [FOO]}}}) "
                + "{ foo{ barEnum}}}")
            .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { in: [null FOO]}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "BarAndFoo")
            .Add(res2, "FOO")
            .Add(res3, "nullAndFoo")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectStringEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barString: { eq: \"testatest\"}}}) "
                    + "{ foo{ barString}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barString: { eq: \"testbtest\"}}}) "
                    + "{ foo{ barString}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barString: { eq: null}}}){ foo{ barString}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "testatest")
            .Add(res2, "testbtest")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ObjectStringIn_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barString: { in: [\"testatest\"  \"testbtest\"]}}}) "
                    + "{ foo{ barString}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barString: { in: [\"testbtest\" null]}}}) "
                    + "{ foo{ barString}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barString: { in: [\"testatest\"]}}}) "
                    + "{ foo{ barString}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "testatestAndtestb")
            .Add(res2, "testbtestAndNull")
            .Add(res3, "testatest")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ArrayObjectNestedArraySomeStringEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo:{ objectArray: { "
                    + "some: { foo: { barString: { eq: \"a\"}}}}}}) "
                    + "{ foo { objectArray { foo { barString}}}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo:{ objectArray: { "
                    + "some: { foo: { barString: { eq: \"d\"}}}}}}) "
                    + "{ foo { objectArray { foo { barString}}}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo:{ objectArray: { "
                    + "some: { foo: { barString: { eq: null}}}}}}) "
                    + "{ foo { objectArray { foo {barString}}}}}")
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
    public async Task Create_ArrayObjectNestedArrayAnyStringEqual_Expression()
    {
        // arrange
        var tester = _cache.CreateSchema<Bar, BarFilterInput>(s_barEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { objectArray: { any: false}}}) "
                    + "{ foo { objectArray  { foo { barString }}}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { objectArray: { any: true}}}) "
                    + "{ foo { objectArray  { foo { barString }}}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { objectArray: { any: null}}}) "
                    + "{ foo { objectArray  { foo { barString }}}}}")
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
    public async Task Create_ObjectNull()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barEnum: { neq: BAR}}}) "
                    + "{ foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);
        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { foo: null}) { foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);
        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root { foo{ barEnum}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "selected")
            .Add(res2, "null")
            .Add(res3, "all")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_ApplyNoCondition_When_FieldFilterIsEmpty()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(
            s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { foo: { } }) { foo { barShort } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument("{ root(where: { foo: { barShort: { } } }) { foo { barShort } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barShort: { }, barBool: { eq: true } } }) "
                    + "{ foo { barShort } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res4 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barBool: { eq: true }, barShort: { } } }) "
                    + "{ foo { barShort } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "empty object")
            .Add(res2, "empty operations")
            .Add(res3, "empty field first")
            .Add(res4, "empty field last")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task ExecuteAsync_Should_CheckParentForNull_When_NestedFilterHasSeveralFields()
    {
        // arrange
        var tester = _cache.CreateSchema<BarNullable, BarNullableFilterInput>(
            s_barNullableEntities);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barShort: { eq: 12 }, barBool: { eq: true } } }) "
                    + "{ foo { barShort } } }")
                .Build(),
            TestContext.Current.CancellationToken);
        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { foo: { barBool: { eq: true }, barShort: { eq: 12 } } }) "
                    + "{ foo { barShort } } }")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "short first")
            .Add(res2, "bool first")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    public class Foo
    {
        public int Id { get; set; }

        public short BarShort { get; set; }

        public string BarString { get; set; } = "";

        public BarEnum BarEnum { get; set; }

        public bool BarBool { get; set; }

        public List<Bar>? ObjectArray { get; set; } = [];
    }

    public class FooNullable
    {
        public int Id { get; set; }

        public short? BarShort { get; set; }

        public string? BarString { get; set; }

        public BarEnum? BarEnum { get; set; }

        public bool? BarBool { get; set; }

        public List<BarNullable>? ObjectArray { get; set; }
    }

    public class Bar
    {
        public int Id { get; set; }

        public Foo Foo { get; set; } = null!;
    }

    public class BarNullable
    {
        public int Id { get; set; }

        public FooNullable? Foo { get; set; }
    }

    public class BarFilterInput : FilterInputType<Bar>;

    public class BarNullableFilterInput : FilterInputType<BarNullable>;

    public enum BarEnum
    {
        FOO,
        BAR,
        BAZ,
        QUX
    }
}
