using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public partial class FactoryBindingTests
{
    private const string Alpha = """
        using Foam;
        namespace Alpha;
        public record Missing;
        [Step] public partial record Load(int Id)
        {
            private Result<int> Execute() => Flow.Error(new Missing());
        }
        """;

    private const string Beta = """
        using Foam;
        namespace Beta;
        public record Deleted;
        [Step] public partial record Load(int Id)
        {
            private Result<int> Execute() => Flow.Error(new Deleted());
        }
        """;

    [Theory]
    [InlineData("Static", "global using static {0}.SExtensions;", "Load(Id)")]
    public async Task Link_Should_ChangeTheBoundError_When_AGlobalImportChanges(
        string name,
        string directive,
        string call)
    {
        // arrange
        var test = Create(call, "");
        test.Add(string.Format(directive, "Alpha"), "Imports.cs");
        var original = test.Run();
        var unchanged = test.Fork();

        // act
        test.Replace("Imports.cs", string.Format(directive, "Beta"));
        var cancellationToken = TestContext.Current.CancellationToken;
        var runs = await Task.WhenAll(
            Task.Run(test.Run, cancellationToken),
            Task.Run(unchanged.Run, cancellationToken));

        // assert
        await AssertErrorAsync(runs[0], "Beta.Deleted");
        await AssertErrorAsync(runs[1], "Alpha.Missing");
        await AssertMatchesFreshAsync(test, runs[0]);
        await AssertMatchesFreshAsync(unchanged, runs[1]);
        await runs[0].GetSnapshot(name, previous: original).MatchMarkdownAsync(cancellationToken);
    }

    [Theory]
    [InlineData("Relative", "using global::App.Area.Beta;", "Area.Beta.S.Load(Id)")]
    public async Task Link_Should_ReportAnOpaqueCall_When_AQualifiedFactoryIsDeleted(
        string name,
        string directive,
        string call)
    {
        // arrange
        var test = Create(call, directive);
        test.Replace("Beta.cs", GroupSteps(Beta.Replace("namespace Beta;", "namespace App.Area.Beta;")));
        var original = test.Run();

        // act
        test.Replace(
            "Beta.cs",
            GroupSteps(
                """
                using Foam;
                namespace App.Area.Beta;
                [Step] public partial record Keep
                {
                    private Result<int> Execute() => Flow.Ok(0);
                }
                """));
        var edited = test.Run();

        // assert
        await AssertErrorAsync(original, "App.Area.Beta.Deleted");
        Assert.Equal(["FOAM210"], edited.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Null(edited.Output.GetTypeByMetadataName("App.Read+Error"));
        await AssertMatchesFreshAsync(test, edited);
        await edited.GetSnapshot(name, previous: original).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ReportAmbiguity_When_AGloballyImportedCandidateAppears()
    {
        // arrange
        var test = Create("Load(Id)", "");
        test.Add("global using static Alpha.SExtensions; global using static Beta.SExtensions;", "Imports.cs");
        test.Replace("Beta.cs", GroupSteps(Beta.Replace("record Load(int Id)", "record Keep(int Id)")));
        var original = test.Run();

        // act
        test.Add(
            GroupSteps(
                """
                using Foam;
                namespace Beta;
                [Step] public partial record Load(int Id)
                {
                    private Result<int> Execute() => Flow.Error(new Deleted());
                }
                """),
            "Candidate.cs");
        var added = test.Run();
        var withCandidate = test.Fork();
        test.Remove("Candidate.cs");
        var removed = test.Run();

        // assert
        await AssertErrorAsync(original, "Alpha.Missing");
        Assert.Equal(["FOAM202"], added.GeneratorDiagnostics.Select(static issue => issue.Id));
        await AssertErrorAsync(removed, "Alpha.Missing");
        await AssertMatchesFreshAsync(withCandidate, added);
        await AssertMatchesFreshAsync(test, removed);
        await added.GetSnapshot(previous: original).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_UseTheNearerImport_When_AGlobalStaticImportHasTheSameName()
    {
        // arrange
        var test = Create("Load(Id)", "using static Beta.SExtensions;");
        test.Add("global using static Alpha.SExtensions;", "Imports.cs");

        // act
        var run = test.Run();

        // assert
        await AssertErrorAsync(run, "Beta.Deleted");
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_RespectTheReceiver_When_AValueShadowsAFactoryAlias()
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Alpha));
        test.Add("global using Pick = Alpha.S;", "Imports.cs");
        test.Add("""
            using Foam;
            namespace App;
            public class Custom
            {
                public IStep<int> Load(int id) => Flow.Ok(id);
            }
            [Step] public partial record Read(int Id, Custom Pick)
            {
                private IStep<int> Execute() => Pick.Load(Id);
            }
            [Step] public partial record ReadInLambda(int Id)
            {
                private IStep<int> Execute() => Flow.Ok(new Custom()).Then(Pick => Pick.Load(Id));
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(["FOAM201", "FOAM201", "FOAM212", "FOAM212"],
            run.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Null(run.Output.GetTypeByMetadataName("App.Read+Error"));
        Assert.Null(run.Output.GetTypeByMetadataName("App.ReadInLambda+Error"));
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ReportFactoryMismatch_When_AnAuthoredMethodShadowsAGlobalImport()
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Alpha));
        test.Add("global using static Alpha.SExtensions;", "Imports.cs");
        test.Add("""
            using Foam;
            namespace App;
            [Step] public partial record Read(int Id)
            {
                internal static IStep<int> Load(int id) => Flow.Ok(id);
                private IStep<int> Execute() => Load(Id);
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Equal(["FOAM201", "FOAM206"], (await run.AnalyzeAsync()).Select(static issue => issue.Id));
        Assert.Null(run.Output.GetTypeByMetadataName("App.Read+Error"));
    }

    [Theory]
    [InlineData("Generated", "record Ok(int Id)", "Alpha.SExtensions", new[] { "Alpha.Missing" })]
    [InlineData("Imported", "record Ok(int Id)", "Alpha.SExtensions", new[] { "Alpha.Missing" })]
    [InlineData("BuiltIn", "record Load(int Id)", "Foam.Flow", new string[0])]
    public async Task Link_Should_UseTheBoundMethodContract_When_OkIsStaticallyImported(
        string name,
        string declaration,
        string containingType,
        string[] expectedErrors)
    {
        // arrange
        var source = GroupSteps(Alpha.Replace("record Load(int Id)", declaration));
        var producer = name == "Imported" ? new CompilationTest(source, "Producer").Run() : null;
        var test = new CompilationTest(producer is null ? source : "", reference: producer?.EmitReference(true));
        test.Add($"global using static {containingType};", "Imports.cs");
        test.Add("""
            using Foam;
            namespace App;
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => Ok(Id);
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(containingType, GetBoundMethod(run, "Ok").ContainingType.ToDisplayString());
        AssertErrors(run, "App.Read", expectedErrors);
        Assert.Empty(await GetUsageDiagnosticsAsync(run));
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(name, reference: producer).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Invocation", "Root.S.@Load(Id)")]
    [InlineData("Escaped", "Flow.Ok(Id).Then(id => Root.S.@Load(id))")]
    [InlineData("Trivia", "Flow.Ok(Id).Then(id => Root.S. /* operation */ Load(id))")]
    public async Task Link_Should_UseIdentifierValue_When_AFactoryNameHasEscapingOrTrivia(string name, string call)
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Alpha.Replace("namespace Alpha;", "namespace Root;")));
        test.Add($$"""
            using Foam;
            using Root;
            namespace App;
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => {{call}};
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal("Root.SExtensions", GetFactoryOwner(GetBoundMethod(run, "Load")));
        await AssertErrorsAsync(run, "App.Read", ["Root.Missing"]);
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(name).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_UseTheLocalReceiver_When_ItShadowsAGlobalAlias()
    {
        // arrange
        var test = Create("S.Load(Id)", "");
        test.Add("global using S = Alpha.SExtensions;", "Imports.cs");
        test.Add(GroupSteps(Beta.Replace("namespace Beta;", "namespace App;")), "Local.cs");
        var original = test.Run();

        // act
        test.Remove("Local.cs");
        var removed = test.Run();

        // assert
        Assert.Equal(("App.SExtensions", "App.Deleted"), GetBinding(original, "Load", "App.Read"));
        Assert.Equal(["FOAM210"], removed.GeneratorDiagnostics.Select(static issue => issue.Id));
        await AssertMatchesFreshAsync(test, removed);
        await removed.GetSnapshot(previous: original).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Direct", "", "S.Load(Id)", false)]
    [InlineData("StaticNestedType", "", "S.Load(Id)", true)]
    public async Task Link_Should_UseTheLocalReceiver_When_AnOuterTypeHasTheSameName(
        string name,
        string directive,
        string call,
        bool nested)
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Beta.Replace("namespace Beta;", "namespace Alpha.App;")));
        test.Add(
            nested
                ? """
                global using static Helpers;
                using Foam;
                internal static class Helpers
                {
                    public static class S
                    {
                        public static IStep<int> Load(int id) => Flow.Ok(id);
                    }
                }
                """
                : """
                using Foam;
                namespace Alpha;
                public static class S
                {
                    public static IStep<int> Load(int id) => Flow.Ok(id);
                }
                """,
            "Outer.cs");
        var localUsing = directive.Length == 0 ? "" : "    " + directive;
        test.Add($$"""
            using Foam;
            namespace Alpha.App
            {
            {{localUsing}}
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{call}};
                }
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(("Alpha.App.SExtensions", "Alpha.App.Deleted"), GetBinding(run, "Load", "Alpha.App.Read"));
        Assert.Empty(await run.AnalyzeAsync());
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(name).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Alias", "Pick", "using Alpha;", "Pick::S.Load(Id)")]
    [InlineData("StaticImport", "Pick", "using static Pick::SExtensions;", "Load(Id)")]
    [InlineData("GlobalKeyword", "@global", "", "global::S.Load(Id)")]
    public async Task Link_Should_ResolveTheNamespace_When_ANamespaceAliasQualifiesSteps(
        string name,
        string alias,
        string directive,
        string call)
    {
        // arrange
        var test = Create(call, directive);
        test.Add($"global using {alias} = Alpha;", "Imports.cs");
        test.Add(GroupSteps(Beta.Replace("namespace Beta;", "")), "Root.cs");

        // act
        var run = test.Run();

        // assert
        var expected = name == "GlobalKeyword" ? ("SExtensions", "Deleted") : ("Alpha.SExtensions", "Alpha.Missing");
        Assert.Equal(expected, GetBinding(run, "Load", "App.Read"));
        Assert.Empty(await run.AnalyzeAsync());
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(name).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("NearestFactory", "global using static Helpers;", "using static Alpha.SExtensions;", "int", null)]
    [InlineData(
        "NearestOrdinary",
        "global using static Alpha.SExtensions;",
        "using static Helpers;",
        "string",
        "CS1503")]
    [InlineData(
        "SameScope",
        "global using static Helpers; global using static Alpha.SExtensions;",
        "",
        "int",
        "CS0121")]
    public async Task Link_Should_UseTheFirstScopeWithTheName_When_StaticImportsOverlap(
        string name,
        string globalImports,
        string localImports,
        string helperParameter,
        string? expectedError)
    {
        // arrange
        var test = Create("Load(Id)", localImports);
        // Keep Beta available for qualified calls without importing its factory as a bare overload.
        test.Add("global using Beta;\n" + globalImports, "Imports.cs");
        test.Add($$"""
            using Foam;
            public static class Helpers
            {
                public static IStep<int> Load({{helperParameter}} id) => Flow.Ok(0);
            }
            """, "Helpers.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(
            expectedError is null ? [] : [expectedError],
            run
                .Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue =>
                    issue.Severity == DiagnosticSeverity.Error && run.Input.ContainsSyntaxTree(issue.Location.SourceTree)
                )
                .Select(static issue => issue.Id));
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(name).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Link_Should_ReportFactoryMismatch_When_AnAuthoredMethodGroupShadowsAGlobalImport()
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Alpha));
        test.Add("global using static Alpha.SExtensions;", "Imports.cs");
        test.Add("""
            using Foam;
            namespace App;
            [Step] public partial record Start(int Id)
            {
                private Result<int> Execute() => Flow.Ok(Id);
            }
            [Step] public partial record Read(int Id)
            {
                internal static IStep<int> Load(int id) => Flow.Ok(id);
                private IStep<int> Execute() => new Start(Id).Then(Load);
            }
            """, "Read.cs");

        // act
        var run = test.Run();

        // assert
        Assert.Equal(("App.Read", null), GetBinding(run, "Load", "App.Read"));
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
        Assert.Equal(["FOAM201", "FOAM206"], (await run.AnalyzeAsync()).Select(static issue => issue.Id));
        await AssertMatchesFreshAsync(test, run);
    }

    [Fact]
    public async Task Link_Should_RetainTheInferredContract_When_FinalBindingSelectsAFactoryNamedOk()
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Alpha.Replace("record Load(int Id)", "record Ok(int Id)")));
        test.Add("global using static Foam.Flow;", "Imports.cs");
        test.Add("""
            using Foam;
            namespace App
            {
                using static Alpha.SExtensions;
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => Ok(Id);
                }
            }
            """, "Read.cs");

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Equal(("Alpha.SExtensions", "Alpha.Missing"), GetBinding(run, "Ok", "App.Read"));
        Assert.Empty(diagnostics);
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Invocation", "private", "Load(Id)", "Alpha.SExtensions", "Alpha.Missing", new string[0])]
    [InlineData(
        "MethodGroup",
        "private",
        "Flow.Ok(Id).Then(Load)",
        "Alpha.SExtensions",
        "Alpha.Missing",
        new string[0])]
    [InlineData("ProtectedInvocation", "protected", "Load(Id)", "App.Base", null, new[] { "FOAM201" })]
    [InlineData("ProtectedMethodGroup", "protected", "Flow.Ok(Id).Then(Load)", "App.Base", null, new[] { "FOAM201" })]
    public async Task Link_Should_RespectAccessibility_When_ABaseMemberSharesAnImportedName(
        string name,
        string accessibility,
        string call,
        string receiver,
        string? error,
        string[] generatorDiagnostics)
    {
        // arrange
        var test = new CompilationTest(GroupSteps(Alpha));
        test.Add("global using static Alpha.SExtensions;", "Imports.cs");
        test.Add($$"""
            using Foam;
            namespace App;

            public record Base
            {
                {{accessibility}} static IStep<int> Load(int id) => Flow.Ok(id);
            }
            """, "Base.cs");
        test.Add($$"""
            using Foam;
            namespace App;

            [Step] public partial record Read(int Id) : Base
            {
                private IStep<int> Execute() => {{call}};
            }
            """, "Read.cs");

        // act
        var run = test.Run();
        var usageDiagnostics = await GetUsageDiagnosticsAsync(run);

        // assert
        Assert.Equal((receiver, error), GetBinding(run, "Load", "App.Read"));
        Assert.Equal(generatorDiagnostics, run.GeneratorDiagnostics.Select(static issue => issue.Id));
        Assert.Equal(accessibility == "protected" ? ["FOAM206"] : [], usageDiagnostics.Select(static issue => issue.Id));
        await AssertMatchesFreshAsync(test, run);
        await run.GetSnapshot(name, diagnostics: run.GeneratorDiagnostics.Concat(usageDiagnostics))
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static async Task<Diagnostic[]> GetUsageDiagnosticsAsync(RunResult run)
        => (await run.Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAnalyzerDiagnosticsAsync(TestContext.Current.CancellationToken)).ToArray();

    private static (string Receiver, string? Errors) GetBinding(RunResult run, string method, string owner)
    {
        var receiver = GetFactoryOwner(GetBoundMethod(run, method));
        var error = run.Output.GetTypeByMetadataName(owner + "+Error");
        return (
            receiver,
            error is null
                ? null
                : string.Join(
                    ", ",
                    error
                        .GetUnionCaseFactories()
                        .SelectMany(static c => c.Parameters)
                        .Select(static p => p.Type.ToDisplayString())));
    }

    private static string GetFactoryOwner(IMethodSymbol method)
        => (method.AssociatedExtensionImplementation ?? method).ContainingType.ToDisplayString();

    private static IMethodSymbol GetBoundMethod(RunResult run, string name, string file = "Read.cs")
    {
        var tree = run.Output.SyntaxTrees.Single(tree => tree.FilePath == file);
        var node = tree.GetRoot(TestContext.Current.CancellationToken).DescendantNodes().OfType<SimpleNameSyntax>()
            .Single(node => node.Identifier.ValueText == name);
        return (IMethodSymbol)run.Output.GetSemanticModel(tree).GetSymbolInfo(node, TestContext.Current.CancellationToken).Symbol!;
    }

    private static async Task AssertOpaqueAsync(RunResult run, string owner, string diagnosticId = "FOAM201")
    {
        string[] expected = [diagnosticId];
        Assert.Equal(expected, run.GeneratorDiagnostics.Select(static issue => issue.Id).Order());
        Assert.Equal(expected, (await run.AnalyzeAsync()).Select(static issue => issue.Id).Order());
        Assert.Null(run.Output.GetTypeByMetadataName(owner + "+Error"));
    }

    private static CompilationTest Create(string call, string directive)
    {
        var test = new CompilationTest(GroupSteps(Alpha));
        test.Add(GroupSteps(Beta), "Beta.cs");
        var imports = directive.Length == 0 ? "" : "    " + directive;
        test.Add($$"""
            using Foam;
            namespace App
            {
            {{imports}}
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{call}};
                }
            }
            """, "Read.cs");
        return test;
    }

    private static string GroupSteps(string source)
    {
        var first = source.IndexOf("[Step]", StringComparison.Ordinal);
        return source[..first] + GroupStepDeclarations(source[first..]);
    }

    private static string GroupStepDeclarations(string declarations)
        => "public static partial class S\n{\n"
        + string.Join(
            '\n',
            declarations.TrimEnd().Split('\n').Select(static line => line.Length == 0 ? line : "    " + line))
        + "\n}\n";

    private static Task AssertErrorAsync(RunResult run, string expected)
        => AssertErrorsAsync(run, "App.Read", [expected]);

    private static async Task AssertErrorsAsync(RunResult run, string owner, string[] expected)
    {
        AssertErrors(run, owner, expected);
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static void AssertErrors(RunResult run, string owner, string[] expected)
    {
        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName(owner + "+Error");
        Assert.Equal(
            expected,
            error
                ?.GetUnionCaseFactories()
                .SelectMany(static c => c.Parameters)
                .Select(static p => p.Type.ToDisplayString())
                ?? []);
    }

    private static async Task AssertMatchesFreshAsync(CompilationTest test, RunResult edited)
    {
        var fresh = test.RunFresh();
        Assert.Equal(Sources(fresh), Sources(edited));
        Assert.Equal((await fresh.AnalyzeAsync()).Select(static issue => issue.ToString()),
            (await edited.AnalyzeAsync()).Select(static issue => issue.ToString()));
        Assert.Equal(fresh.Output.GetDiagnostics().Select(static issue => issue.ToString()).Order(),
            edited.Output.GetDiagnostics().Select(static issue => issue.ToString()).Order());
    }

    private static IEnumerable<(string Name, string Text)> Sources(RunResult run)
        => run.Result.GeneratedSources
            .Select(static source => (source.HintName, source.SourceText.ToString()));
}
