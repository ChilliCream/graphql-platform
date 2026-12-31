using HotChocolate.Types.Analyzers;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace HotChocolate.Types;

public sealed class GeneratedSourceFileNameTests
{
    [Fact]
    public void Generate_Should_AddNameHashToFileNames_When_ObjectAndInterfaceTypeNamesDifferOnlyInCase()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace TestNamespace;

            public interface IEntity
            {
                int Id { get; }
            }

            public sealed class Book : IEntity
            {
                public int Id { get; set; }
            }

            [InterfaceType<IEntity>]
            public static partial class EntityNode
            {
                public static string GetKey([Parent] IEntity entity) => "";
            }

            [ObjectType<Book>]
            public static partial class ENTITYNODE
            {
                public static string GetTitle([Parent] Book book) => "";
            }
            """;

        // act
        var (hintNames, errors) = RunGenerator(source);

        // assert
        Assert.Equal(
            [
                "ENTITYNODE.WaAdMHmlGJHjtEI4nqY7WA.6D67171BE0A75DC1EEF0BD1B973CBA45.hc.g.cs",
                "EntityNode.WaAdMHmlGJHjtEI4nqY7WA.8310BA2BBBDBECC257E9712B86028525.hc.g.cs",
                "HotChocolateTypeModule.735550c.g.cs"
            ],
            hintNames);
        Assert.Empty(errors);
    }

    [Fact]
    public void Generate_Should_KeepFileNames_When_TypeNamesDifferOnlyInCaseInDifferentNamespaces()
    {
        // arrange
        const string source =
            """
            using HotChocolate;
            using HotChocolate.Types;

            namespace Books
            {
                public sealed class Book
                {
                    public int Id { get; set; }
                }

                [ObjectType<Book>]
                public static partial class BookNode
                {
                    public static string GetTitle([Parent] Book book) => "";
                }
            }

            namespace Library
            {
                [ObjectType<Books.Book>]
                public static partial class Booknode
                {
                    public static string GetSubtitle([Parent] Books.Book book) => "";
                }
            }
            """;

        // act
        var (hintNames, errors) = RunGenerator(source);

        // assert
        Assert.Equal(
            [
                "BookNode.YiXrW_igMfdQobA_gQzMag.hc.g.cs",
                "Booknode.TXAlSzqOK8OLYUf6bugTvg.hc.g.cs",
                "HotChocolateTypeModule.735550c.g.cs"
            ],
            hintNames);
        Assert.Empty(errors);
    }

    private static (string[] HintNames, Diagnostic[] Errors) RunGenerator(string source)
    {
        var compilation = TestHelper.CreateCompilation(source);
        GeneratorDriver driver = CSharpGeneratorDriver.Create(new GraphQLServerGenerator());

        driver = driver.RunGeneratorsAndUpdateCompilation(
            compilation,
            out var updatedCompilation,
            out var generatorDiagnostics,
            TestContext.Current.CancellationToken);

        var hintNames = driver.GetRunResult().Results.Single().GeneratedSources
            .Select(t => t.HintName)
            .ToArray();
        var errors = generatorDiagnostics
            .Concat(updatedCompilation.GetDiagnostics(TestContext.Current.CancellationToken))
            .Where(t => t.Severity == DiagnosticSeverity.Error)
            .ToArray();

        return (hintNames, errors);
    }
}
