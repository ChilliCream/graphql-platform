using HotChocolate.Execution;

namespace HotChocolate.Data.Filters.Expressions;

public sealed class QueryableFilterVisitorInterfacesTests
    : IClassFixture<SchemaCache>
{
    private static readonly BarInterface[] s_barEntities =
    [
        new() { Test = new InterfaceImpl1 { Prop = "a" } },
        new() { Test = new InterfaceImpl1 { Prop = "b" } }
    ];

    private readonly SchemaCache _cache;

    public QueryableFilterVisitorInterfacesTests(SchemaCache cache)
    {
        _cache = cache;
    }

    [Fact]
    public async Task Create_InterfaceStringEqual_Expression()
    {
        // arrange
        var tester = _cache
            .CreateSchema<BarInterface, FilterInputType<BarInterface>>(
                s_barEntities,
                configure: Configure);

        // act
        var res1 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { test: { prop: { eq: \"a\"}}}) "
                    + "{ test{ prop }}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res2 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { test: { prop: { eq: \"b\"}}}) "
                    + "{ test{ prop }}}")
                .Build(),
            TestContext.Current.CancellationToken);

        var res3 = await tester.ExecuteAsync(
            OperationRequestBuilder.New()
                .SetDocument(
                    "{ root(where: { test: { prop: { eq: null}}}) "
                    + "{ test{ prop}}}")
                .Build(),
            TestContext.Current.CancellationToken);

        // assert
        await Snapshot
            .Create()
            .Add(res1, "a")
            .Add(res2, "b")
            .Add(res3, "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    private static void Configure(ISchemaBuilder builder)
    {
        builder.AddObjectType<InterfaceImpl1>();
        builder.AddObjectType<InterfaceImpl2>();
    }

    public interface ITest
    {
        string Prop { get; set; }
    }

    public class InterfaceImpl1 : ITest
    {
        public string Prop { get; set; } = null!;

        public string Specific1 { get; set; } = null!;
    }

    public class InterfaceImpl2 : ITest
    {
        public string Prop { get; set; } = null!;

        public string Specific2 { get; set; } = null!;
    }

    public class BarInterface
    {
        public ITest Test { get; set; } = null!;
    }
}
