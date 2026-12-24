using System.Runtime.CompilerServices;
using CookieCrumble;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class FactoryConstructorTests
{
    [Fact]
    public async Task Generate_Should_BindStatically_When_AFactoryInputIsDynamic()
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public partial record Verify(IStep<int> Next, dynamic? Item)
            {
                private IStep<int> Execute() => Next;
            }
            """, reference: MetadataReference.CreateFromFile(typeof(DynamicAttribute).Assembly.Location));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal([TypeKind.Dynamic, TypeKind.Dynamic], GetFactoryConstructors(run.Output)
            .Select(static method => method.Parameters[1].Type.TypeKind));
        Assert.Empty(await run.AnalyzeAsync());
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[System.Runtime.CompilerServices.OverloadResolutionPriority(1)]")]
    public void Generate_Should_RejectTheDeclaration_When_ASecondConstructorIsAddedInAnotherPart(string attribute)
    {
        // arrange
        var test = new CompilationTest("""
            using Foam;

            [Step]
            public sealed partial record Verify(int Item)
            {
                private Result<int> Execute() => Flow.Ok(Item);
            }
            """);
        const string emptyPart = "public sealed partial record Verify;";
        test.Add(emptyPart, "Verify.Extra.cs");
        var before = test.Run();

        // act
        test.Replace("Verify.Extra.cs", $$"""
            public sealed partial record Verify
            {
                {{attribute}} private Verify(string item) : this(item.Length) { }
            }
            """);
        var edited = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Verify.Extra.cs", emptyPart);
        var restored = test.Run();

        // assert
        before.AssertValid();
        foreach (var run in new[] { edited, fresh })
        {
            var issue = Assert.Single(run.GeneratorDiagnostics);
            Assert.Equal("FOAM104", issue.Id);
            Assert.Contains("bypasses the input list", issue.GetMessage());
            Assert.Equal(("Steps.cs", "Verify"), (issue.Location.GetLineSpan().Path,
                ReadSite(run, issue)));
            Assert.Empty(run.Result.GeneratedSources);
        }
        restored.AssertValid();
        Assert.Equal(before.Result.GeneratedSources.Select(source => source.SourceText.ToString()),
            restored.Result.GeneratedSources.Select(source => source.SourceText.ToString()));
    }

    private static IEnumerable<IMethodSymbol> GetFactoryConstructors(Compilation compilation)
    {
        foreach (var tree in compilation.SyntaxTrees)
        {
            foreach (var creation in tree.GetRoot().DescendantNodes().OfType<ObjectCreationExpressionSyntax>())
            {
                if (creation.Type is IdentifierNameSyntax { Identifier.ValueText: "Verify" }
                    && creation.Parent?.Parent?.Parent is ClassDeclarationSyntax
                    {
                        Identifier.ValueText: "Steps" or "StepExtensions"
                    })
                {
                    yield return (IMethodSymbol)compilation.GetSemanticModel(tree).GetSymbolInfo(creation).Symbol!;
                }
            }
        }
    }

    private static string ReadSite(RunResult run, Diagnostic issue)
        => run.Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path)
            .GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan);
}
