using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;
using HotChocolate.Data.Filters;
using HotChocolate.Execution;
using HotChocolate.Execution.Configuration;
using HotChocolate.Types;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Data;

[Collection(SchemaCacheCollectionFixture.DefinitionName)]
public sealed class QueryableFilterVisitorInterfacesTests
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
        var tester = await _cache
            .CreateSchemaAsync<BarInterface, FilterInputType<BarInterface>>(s_barEntities,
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
            .Create().AddResult(
                res1,
                "a").AddResult(
                res2,
                "ba").AddResult(
                res3,
                "null")
            .MatchAsync(TestContext.Current.CancellationToken);
    }

    private static void Configure(IRequestExecutorBuilder builder)
        => builder
            .AddObjectType<InterfaceImpl1>(x => x.Implements<InterfaceType<Test>>())
            .AddObjectType<InterfaceImpl2>(x => x.Implements<InterfaceType<Test>>())
            .AddInterfaceType<Test>();

    [JsonDerivedType(typeof(InterfaceImpl1), typeDiscriminator: "impl1")]
    [JsonDerivedType(typeof(InterfaceImpl2), typeDiscriminator: "impl2")]
    public abstract class Test
    {
        [Key]
        public int Id { get; set; }

        public string Prop { get; set; } = null!;
    }

    public class InterfaceImpl1 : Test
    {
        public string Specific1 { get; set; } = null!;
    }

    public class InterfaceImpl2 : Test
    {
        public string Specific2 { get; set; } = null!;
    }

    public class BarInterface
    {
        [Key]
        public int Id { get; set; }

        public Test Test { get; set; } = null!;
    }
}
