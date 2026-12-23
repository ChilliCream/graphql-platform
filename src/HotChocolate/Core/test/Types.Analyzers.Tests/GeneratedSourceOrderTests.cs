using System.Text;
using HotChocolate.Types.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HotChocolate.Types;

public sealed class GeneratedSourceOrderTests
{
    [Fact]
    public void Generate_Should_AddSourcesInOrdinalOrder_When_ManyTypesAreGenerated()
    {
        // arrange
        var compilation = TestHelper.CreateCompilation(CreateSourceWithTypes(count: 40));
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new GraphQLServerGenerator());

        // act
        driver = driver.RunGenerators(compilation, TestContext.Current.CancellationToken);

        // assert
        var result = driver.GetRunResult().Results.Single();
        var hintNames = result.GeneratedSources.Select(t => t.HintName).ToArray();
        Assert.Null(result.Exception);
        Assert.Equal(81, hintNames.Length);
        Assert.Equal(hintNames.Order(StringComparer.Ordinal), hintNames);
    }

    private static string CreateSourceWithTypes(int count)
    {
        var source = new StringBuilder();
        source.AppendLine(
            """
            using System.Threading;
            using System.Threading.Tasks;
            using HotChocolate;
            using HotChocolate.Types;
            using HotChocolate.Types.Pagination;

            namespace TestNamespace;
            """);

        for (var i = 0; i < count; i++)
        {
            source.AppendLine(
                $$"""
                public sealed class Book{{i}}
                {
                    public int Id { get; set; }
                }

                [ObjectType<Book{{i}}>]
                public static partial class Book{{i}}Node
                {
                    public static string GetTitle([Parent] Book{{i}} book) => "";
                }

                [QueryType]
                public static partial class Book{{i}}Queries
                {
                    public static Task<Connection<Book{{i}}>> GetBooks{{i}}Async(
                        GreenDonut.Data.PagingArguments pagingArgs,
                        CancellationToken cancellationToken)
                        => default!;
                }
                """);
        }

        return source.ToString();
    }
}
