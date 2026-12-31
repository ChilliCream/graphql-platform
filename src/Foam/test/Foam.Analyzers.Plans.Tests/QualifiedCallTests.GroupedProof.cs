using Foam.Analyzers.Binding;
using Foam.Analyzers.Inspectors;

namespace Foam.Analyzers.Tests;

public sealed partial class QualifiedCallTests
{
    [Theory]
    [InlineData("Check", "a", "-")]
    [InlineData("Check", "Number > 3 ? a : a", "-")]
    [InlineData("Check", "a with { Id = 2 }", "-")]
    [InlineData("Check", "(Project)a", "-")]
    [InlineData("Check", "new Project(a.Id)", "-")]
    [InlineData("Check", "(a, 1).Item1", "-")]
    [InlineData("Check", "new[] { a }[0]", "-")]
    [InlineData("CheckEntity", "Number > 3 ? a : a", "FOAM401")]
    [InlineData("CheckEntity", "a with { Id = 2 }", "FOAM401")]
    public async Task Link_Should_PreserveTheProof_When_ACompetingImportAffectsAnInferredWrapper(
        string check,
        string value,
        string issue)
    {
        // arrange
        var call = Qualify(
            $"Load(Project).Then(a => S.{check}(a).Then(Guard(a, Flow.Ok({value}))))"
                + ".Then(v => S.Note(Describe.It(v)))",
            "Leaves.S.",
            "Wrappers.S.");
        var result =
            issue == OverloadObservation.None ? "Leaves.Load, Project Project { Id = 2 }" : OverloadObservation.None;

        // act
        var legacy = await ReadAsync(Setup.SameNames, StaticUsings, call, legacy: true);
        var written = await ReadAsync(Setup.SameNames, StaticUsings, call.Replace("Flow.Ok(", "Flow.Ok<Project>("));
        var inferred = await ReadAsync(Setup.SameNames, StaticUsings, call);

        // assert
        Assert.Equal(
            (issue, OverloadObservation.None, result),
            (legacy.FoamDiagnostics, legacy.CSharpErrors, legacy.Ran));
        Assert.Equal(legacy, WithoutGroupNames(written));
        Assert.Equal(written, inferred);
    }

    [Fact]
    public async Task Link_Should_ReportTheMismatch_When_RecoveryDoesNotExplainTheChangedTypeArgument()
    {
        // arrange
        var body = Qualify(
            "Load(Project).Then(a => Tagged(Load(a), TagOf.From(Load(a)))).Then(v => S.Note(Describe.It(v)))",
            "Leaves.S.",
            "Wrappers.S.");
        var (test, _) = Create(Setup.SameNames, StaticUsings, body);
        test.Add(
            """
            using Foam;
            using Model;
            namespace App;
            public static class TagOf
            {
                public static Entity From(IStep<Project> step) => new Entity(1);
                public static Project From(IStep<Project, Never> step) => new Project(2);
            }
            """,
            "Tags.cs");

        // act
        var result = test.Run(allowAuthoredErrors: true);

        // assert
        Assert.Equal("FOAM206", Assert.Single(await result.AnalyzeAsync()).Id);
    }

    [Theory]
    [InlineData(Setup.Referenced, false)]
    [InlineData(Setup.SameNames, true)]
    public void Inspect_Should_RequestDeclarations_When_AnImportedStepSuppliesARecoveryType(Setup setup, bool expected)
    {
        // arrange
        var (test, _) = Create(setup, StaticUsings, QualifiedTaggedCall());
        var token = TestContext.Current.CancellationToken;
        var compilation = test.Compilation;
        var tree = compilation.SyntaxTrees.Single(static item => item.FilePath == "Caller.cs");
        var declaration = Assert.Single(DeclarationInspector.FindCandidates(tree.GetRoot(token)));
        var model = compilation.GetSemanticModel(tree);
        var symbols = KnownTypeSymbols.GetOrCreate(compilation);
        var binder = new OverloadBinder(compilation, declarations: null);
        var inspector = new DeclarationInspector(new FactoryUsingResolver(compilation, default, token), binder);

        // act
        var inspected = inspector.TryHandle(symbols, declaration, model, token, out _);

        // assert
        Assert.True(inspected);
        Assert.Equal((expected, expected), (binder.NeedsDeclarations, binder.RecoveredMethods is { Count: 1 }));
    }

    [Fact]
    public async Task Link_Should_MatchAFreshRun_When_TheCompetingImportIsRemoved()
    {
        // arrange
        var (test, _) = Create(Setup.SameNames, StaticUsings, QualifiedTaggedCall());
        const string import = "using static Other.SExtensions;";
        var token = TestContext.Current.CancellationToken;
        var source = test.Compilation.SyntaxTrees.Single(static tree => tree.FilePath == "Caller.cs").GetText(token);
        test.Replace("Caller.cs", source.ToString().Replace(import, "", StringComparison.Ordinal));
        test.Add("global " + import, "Competing.cs");
        var original = test.Run();
        original.AssertValid();

        // act
        test.Remove("Competing.cs");
        var edited = test.Run();
        var fresh = test.RunFresh();

        // assert
        edited.AssertValid();
        Assert.Empty(await edited.AnalyzeAsync());
        Assert.Empty(await fresh.AnalyzeAsync());
        Assert.Equal(ReadSources(fresh), ReadSources(edited));

        static IEnumerable<(string Name, string Text)> ReadSources(RunResult run)
            => run
                .Result.GeneratedSources.OrderBy(static source => source.HintName, StringComparer.Ordinal)
                .Select(static source => (source.HintName, source.SourceText.ToString()));
    }

    private static string QualifiedTaggedCall()
        => Qualify(
            "Load(Project).Then(a => Tagged(Load(a), a)).Then(v => S.Note(Describe.It(v)))",
            "Leaves.S.",
            "Wrappers.S.");
}
