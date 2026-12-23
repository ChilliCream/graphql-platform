using HotChocolate.Execution;
using Microsoft.EntityFrameworkCore;

namespace HotChocolate.Data.Projections;

public sealed class QueryableProjectionComplexTypeTests
{
    private static readonly Foo[] s_fooEntities =
    [
        new() { Bar = new Bar { Baz = "testatest" } },
        new() { Bar = new Bar { Baz = "testbtest" } }
    ];

    private readonly SchemaCache _cache = new SchemaCache();

    [Fact]
    public async Task Create_Complex_Type()
    {
        // arrange
        var tester = _cache.CreateSchema(s_fooEntities, OnModelCreating);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    """
                    {
                        root {
                            bar {
                                baz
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

    private static void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Foo>().ComplexProperty(f => f.Bar);
    }

    public class Foo
    {
        public int Id { get; set; }

        public Bar Bar { get; set; } = null!;
    }

    public record Bar
    {
        public string Baz { get; set; } = null!;
    }
}
