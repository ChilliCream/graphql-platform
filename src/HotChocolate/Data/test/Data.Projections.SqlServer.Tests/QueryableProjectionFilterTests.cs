using System.Reflection;
using HotChocolate.Execution;
using HotChocolate.Types;
using Microsoft.EntityFrameworkCore;
using static CookieCrumble.TestEnvironment;

namespace HotChocolate.Data.Projections;

public sealed class QueryableProjectionFilterTests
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
                NestedObject = new BarDeep { Foo = new FooDeep { BarShort = 12, BarString = "a" } },
                ObjectArray = [new() { Foo = new FooDeep { BarShort = 12, BarString = "a" } }]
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
                NestedObject = new BarDeep { Foo = new FooDeep { BarShort = 12, BarString = "d" } },
                ObjectArray = [new() { Foo = new FooDeep { BarShort = 14, BarString = "d" } }]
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
                ObjectArray = [new() { Foo = new FooDeep { BarShort = 12 } }]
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
                ObjectArray = [new BarNullableDeep { Foo = new FooDeep { BarShort = 9 } }]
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
                ObjectArray = [new BarNullableDeep { Foo = new FooDeep { BarShort = 14 } }]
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
        }
    ];

    private static readonly BarNullable[] s_barWithoutRelation =
    [
        new()
        {
            Foo = new FooNullable
            {
                BarEnum = BarEnum.BAR,
                BarShort = 15,
                NestedObject = new BarNullableDeep
                {
                    Foo = new FooDeep { BarString = "Foo" }
                }
            }
        },
        new() { Foo = new FooNullable { BarEnum = BarEnum.FOO, BarShort = 14 } },
        new()
    ];

    private static readonly ParentWithObliviousNavigation[] s_parentsWithObliviousNavigation =
    [
        new() { Child = new OptionalChild() },
        new()
    ];

    private static readonly Store[] s_stores =
    [
        new()
        {
            Aisles =
            [
                new() { Shelves = [new() { Products = [new() { Name = "a" }] }] },
                new() { Shelves = [new() { Products = [new() { Name = "b" }] }] }
            ]
        }
    ];

    private readonly SchemaCache _cache = new();

    [Fact]
    public async Task Create_DeepFilterObjectTwoProjections()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barEntities, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            foo {
                                objectArray(
                                    where: {
                                        foo: {
                                            barString: {
                                                eq: "a"
                                            }
                                        }
                                    }
                                ) {
                                    foo {
                                        barString
                                        barShort
                                    }
                                }
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create(Postfix([NET10_0]))
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ListObjectDifferentLevelProjection()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barEntities, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            foo {
                                barString
                                objectArray(
                                    where: {
                                        foo: {
                                            barString: {
                                                eq: "a"
                                            }
                                        }
                                    }
                                ) {
                                    foo {
                                        barString
                                        barShort
                                    }
                                }
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create(Postfix([NET10_0]))
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_DeepFilterObjectTwoProjections_Nullable()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barNullableEntities, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            foo {
                                objectArray(
                                    where: {
                                        foo: {
                                            barString: {
                                                eq: "a"
                                            }
                                        }
                                    }
                                ) {
                                    foo {
                                        barString
                                        barShort
                                    }
                                }
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create(Postfix([NET10_0]))
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Create_ListObjectDifferentLevelProjection_Nullable()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barNullableEntities, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            foo {
                                barString
                                objectArray(
                                    where: {
                                        foo: {
                                            barString: {
                                                eq: "a"
                                            }
                                        }
                                    }
                                ) {
                                    foo {
                                        barString
                                        barShort
                                    }
                                }
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create(Postfix([NET10_0]))
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Should_NotInitializeObject_When_ResultOfLeftJoinIsNull()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barWithoutRelation, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            foo {
                                id
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Should_NotInitializeObject_When_ResultOfLeftJoinIsNull_TwoFields()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barWithoutRelation, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            id
                            foo {
                                id
                                barEnum
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Should_NotInitializeObject_When_ResultOfLeftJoinIsNull_Deep()
    {
        // arrange
        var tester = _cache.CreateSchema(s_barWithoutRelation, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            id
                            foo {
                                id
                                barEnum
                                nestedObject {
                                    foo {
                                        barString
                                    }
                                }
                            }
                        }
                    }
                    """)
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .AddResult(res1)
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Projection_Should_Preserve_Null_When_Optional_Navigation_Nullability_Is_Unknown()
    {
        // arrange
        var childProperty = typeof(ParentWithObliviousNavigation)
            .GetProperty(nameof(ParentWithObliviousNavigation.Child))!;
        var nullabilityInfo = new NullabilityInfoContext().Create(childProperty);
        Assert.Equal(NullabilityState.Unknown, nullabilityInfo.ReadState);

        var tester = _cache.CreateSchema(
            s_parentsWithObliviousNavigation,
            ConfigureObliviousOptionalNavigation,
            objectType: new ObjectType<ParentWithObliviousNavigation>(
                descriptor => descriptor
                    .Field(x => x.Child)
                    .Type<ObjectType<OptionalChild>>()));

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            child {
                                id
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
              "data": {
                "root": [
                  {
                    "child": {
                      "id": 1
                    }
                  },
                  {
                    "child": null
                  }
                ]
              }
            }
            """);
    }

    [Fact]
    public async Task Projection_Should_FilterNestedList_When_ListOperationsAreNested()
    {
        // arrange
        var tester = _cache.CreateSchema(s_stores, ConfigureStores);

        // act
        var result = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            aisles(
                                where: {
                                    shelves: { some: { products: { some: { name: { eq: "a" } } } } }
                                }
                            ) {
                                id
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
              "data": {
                "root": [
                  {
                    "aisles": [
                      {
                        "id": 1
                      }
                    ]
                  }
                ]
              }
            }
            """);
    }

    private static void ConfigureStores(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Store>().HasMany(x => x.Aisles);
        modelBuilder.Entity<Aisle>().HasMany(x => x.Shelves);
        modelBuilder.Entity<Shelf>().HasMany(x => x.Products);
    }

    private static void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Foo>().HasMany(x => x.ObjectArray);
        modelBuilder.Entity<Foo>().HasOne(x => x.NestedObject);
        modelBuilder.Entity<Bar>().HasOne(x => x.Foo);
    }

    private static void ConfigureObliviousOptionalNavigation(ModelBuilder modelBuilder)
    {
        modelBuilder
            .Entity<ParentWithObliviousNavigation>()
            .HasOne(x => x.Child)
            .WithMany()
            .IsRequired(false);
    }

    public class Foo
    {
        public int Id { get; set; }

        public short BarShort { get; set; }

        public string BarString { get; set; } = string.Empty;

        public BarEnum BarEnum { get; set; }

        public bool BarBool { get; set; }

        [UseFiltering]
        public List<BarDeep>? ObjectArray { get; set; }

        public BarDeep? NestedObject { get; set; }
    }

    public class FooDeep
    {
        public int Id { get; set; }

        public short BarShort { get; set; }

        public string BarString { get; set; } = string.Empty;
    }

    public class FooNullable
    {
        public int Id { get; set; }

        public short? BarShort { get; set; }

        public string? BarString { get; set; }

        public BarEnum? BarEnum { get; set; }

        public bool? BarBool { get; set; }

        [UseFiltering]
        [UseSorting]
        public List<BarNullableDeep?>? ObjectArray { get; set; }

        public BarNullableDeep? NestedObject { get; set; }
    }

    public class Bar
    {
        public int Id { get; set; }

        public Foo Foo { get; set; } = null!;
    }

    public class BarDeep
    {
        public int Id { get; set; }

        public FooDeep Foo { get; set; } = null!;
    }

    public class BarNullableDeep
    {
        public int Id { get; set; }

        public FooDeep? Foo { get; set; }
    }

    public class BarNullable
    {
        public int Id { get; set; }

        public FooNullable? Foo { get; set; }
    }

#nullable disable

    public class ParentWithObliviousNavigation
    {
        public int Id { get; set; }

        public OptionalChild Child { get; set; }
    }

#nullable restore

    public class OptionalChild
    {
        public int Id { get; set; }
    }

    public class Store
    {
        public int Id { get; set; }

        [UseFiltering]
        public List<Aisle> Aisles { get; set; } = [];
    }

    public class Aisle
    {
        public int Id { get; set; }

        public List<Shelf> Shelves { get; set; } = [];
    }

    public class Shelf
    {
        public int Id { get; set; }

        public List<Product> Products { get; set; } = [];
    }

    public class Product
    {
        public int Id { get; set; }

        public string Name { get; set; } = "";
    }

    public enum BarEnum
    {
        FOO,
        BAR,
        BAZ,
        QUX
    }
}
