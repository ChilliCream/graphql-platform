using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ReferencedGroupNamespaceTests
{
    [Theory]
    [InlineData(false, "Acme", "Acme.Shop", "G.Num(1)")]
    [InlineData(true, "Acme", "Acme.Shop", "G.Num(1)")]
    [InlineData(false, "Acme", "Acme.Shop", "Acme.G.Num(1)")]
    [InlineData(true, "Acme", "Acme.Shop", "Acme.G.Num(1)")]
    [InlineData(false, "Acme", "Acme", "G.Num(1)")]
    [InlineData(true, "Acme", "Acme", "G.Num(1)")]
    [InlineData(false, "", "Acme.Shop", "G.Num(1)")]
    [InlineData(true, "", "Acme.Shop", "G.Num(1)")]
    [InlineData(false, "", "", "G.Num(1)")]
    [InlineData(true, "", "", "G.Num(1)")]
    [InlineData(false, "Acme", "Acme.Shop", "G.Hold<int>(1)")]
    [InlineData(true, "Acme", "Acme.Shop", "G.Hold<int>(1)")]
    [InlineData(false, "Acme", "Acme.Shop", "G.Around(G.Num(1))")]
    [InlineData(true, "Acme", "Acme.Shop", "G.Around(G.Num(1))")]
    [InlineData(false, "Acme", "Acme.Shop", "G.Write.Commit(1)")]
    [InlineData(true, "Acme", "Acme.Shop", "G.Write.Commit(1)")]
    public void Link_Should_FindTheReferencedGroup_When_ItsNamespaceIsInScope(
        bool metadata,
        string libraryNamespace,
        string consumerNamespace,
        string call)
    {
        // arrange
        var test = Consumer(Library(metadata, libraryNamespace), consumerNamespace, call);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_PickTheNearerGroup_When_ItShadowsAReferencedGroup(bool metadata)
    {
        // arrange
        var test = Consumer(Library(metadata), "Acme.Shop.Area", "G.Num(1)");
        test.Add(
            """
            using Foam;
            using static Foam.Flow;
            namespace Acme.Shop;

            public sealed record LocalFailure;
            public static partial class G
            {
                [Step] public sealed partial record Num(int Value)
                {
                    private Result<int> Execute() => Error(new LocalFailure());
                }
            }
            """,
            "Group.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName("Acme.Shop.Area.Run+Error");
        Assert.NotNull(error);
        var member = Assert.Single(error.GetUnionCaseFactories().SelectMany(factory => factory.Parameters));
        Assert.Equal("Acme.Shop.LocalFailure", member.Type.ToDisplayString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_NotFallBackToTheLibrary_When_APlainTypeShadowsTheGroup(bool metadata)
    {
        // arrange
        var test = Consumer(Library(metadata), "Acme.Shop.Area", "G.Num(1)");
        test.Add("namespace Acme.Shop; public static class G { }", "Group.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == "CS1929");
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.SourceText.ToString().Contains("global::Acme.G.Num", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_SuggestAnAssemblyAlias_When_TwoLibrariesDefineTheSameGroup(bool metadata)
    {
        // arrange
        var test = Consumer(Library(metadata), "Acme.Shop", "G.Num(1)");
        test.AddReference(Library(metadata, assemblyName: "OtherLibrary"));

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == "CS0433");
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM206", diagnostic.Id);
        Assert.Contains("extern alias", diagnostic.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_RequireAnAlias_When_TheReferencedGroupHasNoGlobalAlias(bool metadata)
    {
        // arrange
        var reference = Library(metadata).WithAliases(["Remote"]);
        var unqualified = Consumer(reference, "Acme.Shop", "G.Num(1)");
        var qualified = Consumer(
            reference,
            "Acme.Shop",
            "Remote::Acme.G.Num(1)",
            "extern alias Remote;\nusing Remote::Acme;");

        // act
        var missing = unqualified.Run(allowAuthoredErrors: true);
        var visible = qualified.Run();

        // assert
        Assert.Contains(
            missing.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == "CS0103");
        Assert.DoesNotContain(
            missing.Result.GeneratedSources,
            source => source.SourceText.ToString().Contains("Remote::Acme.G.Num", StringComparison.Ordinal));
        visible.AssertValid();
    }

    private static MetadataReference Library(bool metadata, string scope = "Acme", string assemblyName = "Library")
    {
        var library = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            {{DeclareNamespace(scope)}}

            public sealed record LibraryFailure;
            public static partial class G
            {
                [Step] public sealed partial record Num(int Value)
                {
                    private Result<int> Execute() => Error(new LibraryFailure());
                }

                [Step] public sealed partial record Hold<T>(T Value)
                {
                    private T Execute() => Value;
                }

                [Step] public sealed partial record Around<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Child;
                }

                public static partial class Write
                {
                    [Step] public sealed partial record Commit(int Value)
                    {
                        private int Execute() => Value;
                    }
                }
            }
            """,
            assemblyName).Run();
        library.AssertValid();
        return metadata ? library.EmitReference(metadataOnly: true) : library.Output.ToMetadataReference();
    }

    private static CompilationTest Consumer(
        MetadataReference reference,
        string scope,
        string call,
        string directives = "")
        => new(
            $$"""
            {{directives}}
            using Foam;
            {{DeclareNamespace(scope)}}

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => {{call}};
            }
            """,
            reference: reference);

    private static string DeclareNamespace(string scope) => scope.Length == 0 ? "" : $"namespace {scope};";
}
