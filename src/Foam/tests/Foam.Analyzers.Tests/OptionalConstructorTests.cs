using CookieCrumble;

namespace Foam.Analyzers.Tests;

public class OptionalConstructorTests
{
    [Theory]
    [InlineData("OptionalPassed", "[Optional] int Limit", "new Library.Verify(5)")]
    [InlineData("OptionalOmitted", "[Optional] int Limit", "new Library.Verify()")]
    [InlineData("DefaultOmitted", "int Limit = 7", "new Library.Verify()")]
    [InlineData("AttributedDefaultOmitted", "[Optional, DefaultParameterValue(7)] int Limit", "new Library.Verify()")]
    public async Task Link_Should_KeepThePositionalContract_When_AnOrdinaryInputIsOptional(
        string caseName,
        string parameter,
        string call)
    {
        // arrange
        var library = $$"""
            using System.Runtime.InteropServices;
            using Foam;

            namespace Library;

            [Step]
            public partial record Verify({{parameter}})
            {
                private Result<int> Execute() => Flow.Ok(Limit);
            }
            """;
        var consumer = $$"""
            using Foam;

            namespace Application;

            [Step]
            public partial record Run
            {
                private IStep<int> Execute() => {{call}};
            }
            """;
        var producer = new CompilationTest(library, "Library").Run();
        var local = new CompilationTest(consumer);
        local.Add(library, "Library.cs");
        var imported = new CompilationTest(consumer, reference: producer.EmitReference(metadataOnly: true));

        // act
        var localResult = local.Run();
        var importedResult = imported.Run();

        // assert
        localResult.AssertValid();
        importedResult.AssertValid();
        Assert.Empty(await localResult.AnalyzeAsync());
        Assert.Empty(await importedResult.AnalyzeAsync());
        await importedResult.GetSnapshot(caseName, reference: producer)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Local", "new Library.Verify(Limit: 10)", false, "Next")]
    [InlineData("Imported", "new Library.Verify()", true, "next")]
    public async Task Link_Should_RequireAnExplicitChild_When_ThePositionalChildIsOptional(
        string caseName,
        string call,
        bool useReference,
        string inputName)
    {
        // arrange
        const string library = """
            using System.Runtime.InteropServices;
            using Foam;

            namespace Library;

            [Step]
            public partial record Verify([Optional] IStep<int> Next, [Optional] int Limit)
            {
                private IStep<int> Execute() => Next;
            }
            """;
        var consumer = $$"""
            using Foam;

            namespace Application;

            [Step]
            public partial record Run
            {
                private IStep<int> Execute() => {{call}};
            }
            """;
        var producer = new CompilationTest(library, "Library").Run();
        var test = new CompilationTest(consumer,
            reference: useReference ? producer.EmitReference(metadataOnly: true) : null);
        if (!useReference)
        {
            test.Add(library, "Library.cs");
        }

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM508", diagnostic.Id);
        Assert.Equal($"'{call}' omits child input '{inputName}'. 'Library.Verify' has no explicit child argument here. "
            + $"Pass the child directly as argument '{inputName}'. "
            + "See https://chillicream.com/docs/foam/diagnostics/foam508 or docs/diagnostics/FOAM508.md in the Foam package.",
            diagnostic.GetMessage());
        Assert.Equal(call, consumer.Substring(diagnostic.Location.SourceSpan.Start, diagnostic.Location.SourceSpan.Length));
        await run.GetSnapshot(caseName, reference: useReference ? producer : null, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
