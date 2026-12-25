using CookieCrumble;
using Foam.Analyzers.Filters;
using Microsoft.CodeAnalysis;
using static Microsoft.CodeAnalysis.IncrementalStepRunReason;

namespace Foam.Analyzers.Tests;

public class DeclarationDiscoveryTests
{
    private const string Types = """
        using Foam;
        namespace Area;
        public record Missing;
        public record Gone;
        """;

    private const string Step = Types + """

        [Step] public partial record Load
        {
            private Result<int> Execute() => Flow.Error(new Missing());
        }
        """;

    private const string ConditionalLoad = Types + """

        [Step] public partial record Load(int Id)
        {
            private Result<int> Execute() => Id == 1 ? Flow.Error(new Missing()) : Flow.Ok(Id);
        }
        """;

    private const string Check = """
        using Foam;
        namespace Area;
        [Step] public partial record Check
        {
            private Result<int> Execute() => Flow.Ok(1);
        }
        """;

    [Fact]
    public void Inspect_Should_ReuseEquivalentResults_When_BodyEditsMoveBetweenFiles()
    {
        // arrange
        var test = new CompilationTest(ConditionalLoad);
        test.Add(Check, "Check.cs");
        var surface = new DeclarationSurface(test.Compilation);
        var cache = surface.CreateInspectionCache();
        var cancellationToken = TestContext.Current.CancellationToken;
        var initial = cache.Inspect(test.Compilation, cancellationToken);

        // act
        var equivalent = ConditionalLoad.Replace("Id == 1", "Id == 2");
        test.Replace("Steps.cs", equivalent);
        var firstSurfaceMatches = DeclarationSurface.Comparer.Equals(surface, new DeclarationSurface(test.Compilation));
        var afterFirstEdit = cache.Inspect(test.Compilation, cancellationToken);
        test.Replace("Check.cs", Check.Replace("Ok(1)", "Ok(2)"));
        var secondSurfaceMatches = DeclarationSurface.Comparer.Equals(surface, new DeclarationSurface(test.Compilation));
        var afterSecondEdit = cache.Inspect(test.Compilation, cancellationToken);
        test.Replace("Steps.cs", equivalent.Replace("new Missing()", "new Gone()"));
        var thirdSurfaceMatches = DeclarationSurface.Comparer.Equals(surface, new DeclarationSurface(test.Compilation));
        var afterContractEdit = cache.Inspect(test.Compilation, cancellationToken);

        // assert
        Assert.Equal([true, true, true], new[] { firstSurfaceMatches, secondSurfaceMatches, thirdSurfaceMatches });
        Assert.Same(initial[0], afterFirstEdit[0]);
        Assert.Same(initial[0], afterSecondEdit[0]);
        Assert.Same(initial[1], afterSecondEdit[1]);
        Assert.NotSame(initial[0], afterContractEdit[0]);
    }

    [Fact]
    public void Generate_Should_RefreshTheContract_When_AnEquivalentBodyEditPrecedesAContractEdit()
    {
        // arrange
        var test = new CompilationTest(ConditionalLoad);
        test.Add(Check, "Check.cs");
        var initial = test.Run();
        initial.AssertValid();

        // act
        var equivalent = ConditionalLoad.Replace("Id == 1", "Id == 2");
        test.Replace("Steps.cs", equivalent);
        test.Run();
        test.Replace("Check.cs", Check.Replace("Ok(1)", "Ok(2)"));
        var afterEquivalentEdits = test.Run();
        test.Replace("Steps.cs", equivalent.Replace("new Missing()", "new Gone()"));
        var afterContractEdit = test.Run();

        // assert
        Assert.Equal(Sources(initial), Sources(afterEquivalentEdits));
        Assert.Equal(["Area.Gone"], Errors(afterContractEdit, "Area.Load"));
        AssertMatchesFresh(test, afterContractEdit);
    }

    [Fact]
    public async Task Generate_Should_InspectTheEditedBody_When_TheDeclarationSurfaceIsStable()
    {
        // arrange
        var test = new CompilationTest(Step);
        test.Add("""
            using Foam;
            namespace Area;
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Steps.Load();
            }
            """, "Message.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Steps.cs", Step.Replace("new Missing()", "new Gone()"));
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.InspectionCache", Cached));
        Assert.Equal(1, result.Count("Foam.Analyze.Root", Modified));
        Assert.Equal(["Area.Gone"], Errors(result, "Area.Read"));
        AssertMatchesFresh(test, result);
        await result.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_RefreshTheMarker_When_AnotherPartialContainsTheEditedBody()
    {
        // arrange
        const string implementation = """
            using Foam;
            namespace Area;
            public partial record Load
            {
                private Result<int> Execute() => Flow.Error(new Missing());
            }
            """;
        var test = new CompilationTest(Types + "\n[Step] public partial record Load;");
        test.Add(implementation, "Other.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Other.cs", implementation.Replace("new Missing()", "new Gone()"));
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.InspectionCache", Cached));
        Assert.Equal(["Area.Gone"], Errors(result, "Area.Load"));
        AssertMatchesFresh(test, result);
        await result.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Generate_Should_InvalidateAnUneditedStep_When_AGlobalAliasChanges()
    {
        // arrange
        var test = new CompilationTest(Step.Replace("new Missing()", "new ExternalError()"));
        test.Add("global using ExternalError = Area.Missing;", "Alias.cs");
        var before = test.Run();
        before.AssertValid();

        // act
        test.Replace("Alias.cs", "global using ExternalError = Area.Gone;");
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.InspectionCache", Modified));
        Assert.Equal(["Area.Gone"], Errors(result, "Area.Load"));
        AssertMatchesFresh(test, result);
        await result.GetSnapshot(previous: before).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_IsolateCachedInspections_When_DriversForkBeforeAnAliasChange()
    {
        // arrange
        var original = new CompilationTest(Step);
        original.Add("global using ExternalError = Area.Missing;", "Alias.cs");
        original.Run().AssertValid();
        original.Replace("Steps.cs", Step.Replace("new Missing()", "new ExternalError()"));

        // Both drivers inspect the exact same new tree under different bindings.
        var branch = original.Fork();
        branch.Replace("Alias.cs", "global using ExternalError = Area.Gone;");

        // act
        var changed = branch.Run();
        var unchanged = original.Run();

        // assert
        Assert.Equal(["Area.Gone"], Errors(changed, "Area.Load"));
        Assert.Equal(["Area.Missing"], Errors(unchanged, "Area.Load"));
        AssertMatchesFresh(branch, changed);
        AssertMatchesFresh(original, unchanged);
    }

    [Fact]
    public void Generate_Should_RebindAnImportedStep_When_AReferenceWithTheSameIdentityIsReplaced()
    {
        // arrange
        var before = new CompilationTest(Step, "Feature").Run().EmitReference(metadataOnly: true);
        var after = new CompilationTest(Step.Replace("new Missing()", "new Gone()"), "Feature")
            .Run().EmitReference(metadataOnly: true);
        var test = new CompilationTest("""
            using Foam;
            namespace Host;
            [Step] public partial record Read
            {
                private IStep<int> Execute() => Area.Steps.Load();
            }
            """, reference: before);
        test.Run().AssertValid();

        // act
        test.ReplaceReference(before, after);
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.InspectionCache", Modified));
        Assert.Equal(["Area.Gone"], Errors(result, "Host.Read"));
        AssertMatchesFresh(test, result);
    }

    [Fact]
    public void Generate_Should_InvalidateBindings_When_CompilationOptionsChange()
    {
        // arrange
        var test = new CompilationTest(Step);
        test.Run().AssertValid();

        // act
        test.SetOptions(test.Compilation.Options.WithNullableContextOptions(NullableContextOptions.Disable));
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(1, result.Count("Foam.InspectionCache", Modified));
        AssertMatchesFresh(test, result);
    }

    [Fact]
    public void Generate_Should_UpdateExistingBindings_When_AFileAppearsThenDisappears()
    {
        // arrange
        var test = new CompilationTest(Step.Replace("new Missing()", "new ExternalError()"));
        var initial = test.Run();

        // act
        test.Add("global using ExternalError = Area.Missing;", "Alias.cs");
        var added = test.Run();
        added.AssertValid();
        AssertMatchesFresh(test, added);
        test.Remove("Alias.cs");
        var removed = test.Run();

        // assert
        Assert.Equal(1, added.Count("Foam.InspectionCache", Modified));
        Assert.Equal(1, removed.Count("Foam.InspectionCache", Modified));
        Assert.Equal(["Area.Missing"], Errors(added, "Area.Load"));
        Assert.Equal(Sources(initial), Sources(removed));
        Assert.Equal(Diagnostics(initial), Diagnostics(removed));
        AssertMatchesFresh(test, removed);
    }

    [Theory]
    [InlineData("class Other { int Value => 2; }", Cached)]
    [InlineData("class Other { long Value => 1; }", Modified)]
    [InlineData("#nullable disable\nclass Other { int Value => 1; }", Modified)]
    [InlineData("class Other { int Value => ; }", Modified)]
    [InlineData("System.Console.WriteLine(1); class Other { int Value => 1; }", Modified)]
    public void Generate_Should_ClassifyChangesInOtherFiles_When_AnEditMayAffectBinding(
        string source,
        IncrementalStepRunReason reason)
    {
        // arrange
        var test = new CompilationTest(Step);
        test.Add("class Other { int Value => 1; }", "Other.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Other.cs", source);
        var result = test.Run();

        // assert
        Assert.Equal(1, result.Count("Foam.InspectionCache", reason));
        AssertMatchesFresh(test, result);
    }

    [Theory]
    [InlineData("=> Flow.Error(new Missing());")]
    [InlineData("{ return Flow.Error(new Missing()); }")]
    public void Generate_Should_ReuseOtherInspections_When_AParenthesisIsMissingInsideAMethod(string body)
    {
        // arrange
        var source = Step.Replace("=> Flow.Error(new Missing());", body);
        var test = new CompilationTest(source);
        test.Add("using Foam; [Step] partial record Read { private IStep<int> Execute() => Area.Steps.Load(); }",
            "Read.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Steps.cs", source.Replace("Missing());", "Missing();"));
        var broken = test.Run();
        var freshBroken = test.RunFresh();
        test.Replace("Steps.cs", source);
        var repaired = test.Run();
        var freshRepaired = test.RunFresh();
        var repairedIssues = repaired.GeneratorDiagnostics.Concat(
            repaired.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));

        // assert
        Assert.Equal(["CS1026"],
            broken.Output.GetParseDiagnostics(TestContext.Current.CancellationToken).Select(d => d.Id));
        Assert.Equal([1, 1], new[] { broken, repaired }.Select(run => run.Count("Foam.InspectionCache", Cached)));
        Assert.Empty(repairedIssues);
        Assert.Equal(GeneratedSources(freshBroken, freshRepaired), GeneratedSources(broken, repaired));
        Assert.Equal(GeneratorDiagnostics(freshBroken, freshRepaired), GeneratorDiagnostics(broken, repaired));

        static IEnumerable<(bool Repaired, string Name, string Text)> GeneratedSources(
            RunResult broken,
            RunResult repaired)
            => Sources(broken).Select(file => (false, file.Name, file.Text))
                .Concat(Sources(repaired).Select(file => (true, file.Name, file.Text)));

        static IEnumerable<(bool Repaired, string Message)> GeneratorDiagnostics(RunResult broken, RunResult repaired)
            => Diagnostics(broken).Select(message => (false, message))
                .Concat(Diagnostics(repaired).Select(message => (true, message)));
    }

    [Fact]
    public void Generate_Should_InvalidateInspections_When_TheMethodBoundaryIsMissing()
    {
        // arrange
        var source = Step.Replace("=> Flow.Error(new Missing());", "{ return Flow.Error(new Missing()); }");
        var test = new CompilationTest(source);
        test.Run().AssertValid();

        // act
        test.Replace("Steps.cs", source.Replace("()); }", "());"));
        var result = test.Run();

        // assert
        Assert.Equal(1, result.Count("Foam.InspectionCache", Modified));
        AssertMatchesFresh(test, result);
    }

    [Fact]
    public async Task Generate_Should_RefreshDiagnostics_When_AnEditedPlanIsBrokenThenRepaired()
    {
        // arrange
        var test = new CompilationTest(Step);
        test.Run().AssertValid();
        var invalid = Step.Replace("Flow.Error(new Missing())", "default");

        // act
        test.Replace("Steps.cs", invalid);
        var broken = test.Run();
        var fresh = test.RunFresh();
        test.Replace("Steps.cs", Step);
        var repaired = test.Run();
        var diagnostics = await broken.AnalyzeAsync();
        var freshDiagnostics = await fresh.AnalyzeAsync();

        // assert
        Assert.Equal("FOAM301", Assert.Single(diagnostics).Id);
        Assert.Equal(freshDiagnostics.Select(d => d.ToString()), diagnostics.Select(d => d.ToString()));
        repaired.AssertValid();
        Assert.Empty(await repaired.AnalyzeAsync());
        AssertMatchesFresh(test, repaired);
        await repaired.GetSnapshot(previous: broken).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_RecoverFromCancellation_When_TheNextEditChangesAContract()
    {
        // arrange
        var test = new CompilationTest(Step);
        test.Run().AssertValid();
        test.Replace("Steps.cs", Step.Replace("new Missing()", "new Gone()"));
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        // act
        Assert.ThrowsAny<OperationCanceledException>(() => test.RunWithCancellation(cancellation.Token));
        var result = test.Run();

        // assert
        result.AssertValid();
        Assert.Equal(["Area.Gone"], Errors(result, "Area.Load"));
        AssertMatchesFresh(test, result);
    }

    private static string[] Errors(RunResult result, string name)
        => result
            .Output.GetTypeByMetadataName(name + "+Error")!
            .GetUnionCaseFactories()
            .SelectMany(static constructor => constructor.Parameters)
            .Select(static parameter => parameter.Type.ToDisplayString())
            .ToArray();

    private static void AssertMatchesFresh(CompilationTest test, RunResult edited)
    {
        var fresh = test.RunFresh();
        Assert.Equal(Sources(fresh), Sources(edited));
        Assert.Equal(Diagnostics(fresh), Diagnostics(edited));
    }

    private static IEnumerable<(string Name, string Text)> Sources(RunResult result)
        => result.Result.GeneratedSources.Select(static file => (file.HintName, file.SourceText.ToString()));

    private static IEnumerable<string> Diagnostics(RunResult result)
        => result.GeneratorDiagnostics.Select(static diagnostic => diagnostic.ToString());
}
