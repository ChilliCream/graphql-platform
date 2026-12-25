using System.Collections.Immutable;
using Foam.Analyzers.Generators;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed partial class IncrementalTests
{
    private const string InferredCallLeaves = """
        using Foam;
        [Step] public partial record A(int X) { private int Execute() => X; }
        [Step] public partial record Echo<T>(T Value) { private T Execute() => Value; }
        """;
    private const string GenericTail = "Then(x => Steps.Echo(x)).Map(y => y + 1)";
    // A write to the value of an earlier step is never a plan.
    private const string OkTail = "Then(x => Flow.Ok(x = 2)).Map(y => y + 2)";

    [Theory]
    [InlineData(GenericTail, "FOAM206")]
    [InlineData(OkTail, "FOAM201")]
    public async Task Generate_Should_ReuseUnrelatedRejections_When_ACompositionBodyChanges(string tail, string id)
    {
        // arrange
        var test = CreateInferredCallTest(tail);
        var before = test.Run();
        Assert.Equal(new[] { id, id, id }, before.GeneratorDiagnostics.Select(diagnostic => diagnostic.Id));

        // act
        test.Replace("Edited.cs", InferredCallComposition("Edited", tail, 1000));
        var run = test.Run();

        // assert
        var unrelated = Assert.Single(run.Result.TrackedSteps["Foam.Root.PlanNodeSemantics"].SelectMany(step => step.Outputs),
            output => output.Value is ValueTuple<RecordGenerationInfo, PlanNodeSemanticsInfo> entry
                && entry.Item1.Contract.Identity.DisplayName == "Unrelated");
        Assert.Equal(IncrementalStepRunReason.Cached, unrelated.Reason);
        var originalBatch = GetRejectionBatch(before);
        var updatedBatch = GetRejectionBatch(run);
        // The changed diagnostic makes the batch Modified: Roslyn is not returning the old batch.
        Assert.Equal(IncrementalStepRunReason.Modified, updatedBatch.Reason);
        Assert.NotSame(FindIssue(originalBatch.Checks, "Edited"), FindIssue(updatedBatch.Checks, "Edited"));
        Assert.Same(FindIssue(originalBatch.Checks, "Unrelated"), FindIssue(updatedBatch.Checks, "Unrelated"));
        Assert.Same(FindIssue(originalBatch.Checks, "Neighbour"), FindIssue(updatedBatch.Checks, "Neighbour"));
        Assert.Equal(new[] { id, id, id }, run.GeneratorDiagnostics.Select(diagnostic => diagnostic.Id));
        await AssertFreshParity(test, run);

        static (ImmutableArray<PlanRejectionChecks.Result> Checks, IncrementalStepRunReason Reason) GetRejectionBatch(RunResult result)
        {
            Assert.True(result.Result.TrackedSteps.TryGetValue("Foam.PlanRejection", out var steps),
                "Rejected plans must publish a reusable per-composition decision in the rejection batch.");
            var output = Assert.Single(steps.SelectMany(step => step.Outputs));
            return (Assert.IsType<ImmutableArray<PlanRejectionChecks.Result>>(output.Value), output.Reason);
        }

        static Diagnostic FindIssue(ImmutableArray<PlanRejectionChecks.Result> checks, string step)
            => Assert.IsAssignableFrom<Diagnostic>(Assert.Single(checks, item => item.Step.DisplayName == step).Report);
    }

    [Fact]
    public async Task Generate_Should_RefreshRejection_When_AReferenceAliasIsAddedAndRemoved()
    {
        // arrange
        var dynamicAttribute = MetadataReference.CreateFromFile(
            typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location);
        var reference = new CompilationTest("""
            namespace Operations;
            public static class Imported { public static dynamic Project(this int value) => value; }
            """, name: "Imported", reference: dynamicAttribute).Run().EmitReference();
        var aliased = reference.WithAliases(["Remote"]);
        var globallyVisible = reference.WithAliases(["Remote", "global"]);
        var test = new CompilationTest(InferredCallLeaves, reference: aliased);
        test.AddReference(dynamicAttribute);
        test.Add("""
            namespace Operations;
            public static class Local { public static int Project<T>(this T value) => 1; }
            """, "Operations.cs");
        test.Add("""
            using Foam;
            using Operations;
            [Step] public partial record Read
            {
                private IStep<int> Execute() =>
                    from x in Steps.A(1)
                    let value = x.Project()
                    from y in Steps.A((int)value)
                    select y;
            }
            """, "Read.cs");
        var before = test.Run();
        var beforeTest = test.Fork();

        // act
        test.ReplaceReference(aliased, globallyVisible);
        var added = test.Run();
        var addedTest = test.Fork();
        test.ReplaceReference(globallyVisible, aliased);
        var removed = test.Run();

        // assert
        Assert.Empty(before.GeneratorDiagnostics);
        var diagnostic = Assert.Single(added.GeneratorDiagnostics);
        Assert.Equal("FOAM222", diagnostic.Id);
        Assert.Equal("Read.cs", diagnostic.Location.SourceTree?.FilePath);
        Assert.Empty(removed.GeneratorDiagnostics);
        before.AssertValid();
        removed.AssertValid();
        await AssertFreshParity(beforeTest, before);
        await AssertFreshParity(addedTest, added);
        await AssertFreshParity(test, removed);
    }

    [Fact]
    public async Task Generate_Should_KeepTheAnonymousSlotDiagnostic_When_ProvideHasABindingError()
    {
        // arrange
        const string source = """
            using Foam;
            [Step] public partial record Read(int Id)
            {
                private IStep<int> Execute() => Flow.Provide(Flow.Ok(Id), new { Id })
                    .Then(x => Flow.Ok(new { V = x })).Map(r => r.V);
            }
            """;
        var test = new CompilationTest("public sealed record ProjectScope(int Id);");
        test.Add(source, "Read.cs");
        var anonymous = test.Run();
        var anonymousTest = test.Fork();

        // act
        test.Replace("Read.cs", source.Replace("new { Id }", "new ProjectScope(Id)", StringComparison.Ordinal));
        var concrete = test.Run();
        var concreteTest = test.Fork();
        test.Replace("Read.cs", source);
        var restored = test.Run();

        // assert
        Assert.Equal(["FOAM222", "FOAM509"], DiagnosticIds(anonymous));
        Assert.Equal(["FOAM222"], DiagnosticIds(concrete));
        Assert.Equal(["FOAM222", "FOAM509"], DiagnosticIds(restored));
        foreach (var run in new[] { anonymous, concrete, restored })
        {
            var location = Assert.Single(run.GeneratorDiagnostics, issue => issue.Id == "FOAM222").Location;
            Assert.Equal("new { V = x }", location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(location.SourceSpan));
        }
        await AssertFreshParity(anonymousTest, anonymous);
        await AssertFreshParity(concreteTest, concrete);
        await AssertFreshParity(test, restored);

        static IEnumerable<string> DiagnosticIds(RunResult run)
            => run.GeneratorDiagnostics.Select(static issue => issue.Id).Order(StringComparer.Ordinal);
    }

    [Fact]
    public void Read_Should_ReuseUnrelatedDiagnostic_When_ACompositionBodyChanges()
    {
        // arrange
        var test = CreateInferredCallTest(OkTail);
        var before = test.Run();
        var checks = new PlanRejectionChecks();
        var cancellationToken = TestContext.Current.CancellationToken;
        var first = checks.Read(Rejections(before), before.Input, cancellationToken);

        // act
        test.Replace("Edited.cs", InferredCallComposition("Edited", OkTail, 1));
        var edited = test.Run();
        var next = checks.Read(Rejections(edited), edited.Input, cancellationToken);

        // assert
        var unrelatedBefore = Assert.Single(first, item => item.Step.DisplayName == "Unrelated");
        var unrelatedAfter = Assert.Single(next, item => item.Step.DisplayName == "Unrelated");
        Assert.NotNull(unrelatedBefore.Report);
        Assert.Same(unrelatedBefore.Report, unrelatedAfter.Report);
        Assert.NotSame(Assert.Single(first, item => item.Step.DisplayName == "Edited").Report,
            Assert.Single(next, item => item.Step.DisplayName == "Edited").Report);
    }

    [Fact]
    public void Read_Should_RecheckRejection_When_PrecedingBindingErrorsChange()
    {
        // arrange
        var test = CreateEarlierErrorTest();
        var run = test.Run();
        var draft = Assert.Single(Rejections(run));
        Assert.Contains(draft.BindingErrors, issue => issue.DescriptorId == "FOAM215");
        var checks = new PlanRejectionChecks();
        var cancellationToken = TestContext.Current.CancellationToken;
        Assert.Null(Assert.Single(checks.Read([draft], run.Input, cancellationToken)).Report);

        // act
        var updated = Assert.Single(checks.Read([draft with { BindingErrors = default }], run.Input, cancellationToken));

        // assert
        Assert.Equal("FOAM201", updated.Report?.Id);
    }

    [Fact]
    public async Task Generate_Should_MatchFreshRejections_When_APragmaIsAdded()
    {
        // arrange
        var test = CreateInferredCallTest(GenericTail);
        var before = test.Run();
        Assert.Equal(3, before.GeneratorDiagnostics.Count(issue => issue.Id == "FOAM206"));

        // act
        var source = test.Compilation.SyntaxTrees.Single(tree => tree.FilePath == "Unrelated.cs").GetText(TestContext.Current.CancellationToken).ToString();
        test.Replace("Unrelated.cs", "#pragma warning disable FOAM206\n" + source);
        var edited = test.Run();

        // assert
        Assert.Equal(3, edited.GeneratorDiagnostics.Count(issue => issue.Id == "FOAM206" && !issue.IsSuppressed));
        await AssertFreshParity(test, edited);
    }

    [Fact]
    public async Task Generate_Should_MatchFreshRejections_When_FactoryArityChanges()
    {
        // arrange
        var test = CreateInferredCallTest(GenericTail);
        Assert.Equal(3, test.Run().GeneratorDiagnostics.Count(issue => issue.Id == "FOAM206"));

        // act
        test.Replace("Steps.cs", InferredCallLeaves.Replace("Echo<T>(T Value) { private T Execute()", "Echo(int Value) { private int Execute()"));
        var edited = test.Run();

        // assert
        edited.AssertValid();
        await AssertFreshParity(test, edited);
    }

    [Fact]
    public void Generate_Should_RefreshFallbackError_When_AssemblySuppressionIsAddedAndRemoved()
    {
        // arrange
        var test = CreateEarlierErrorTest();
        Assert.Equal("FOAM215", Assert.Single(test.Run().GeneratorDiagnostics).Id);

        // act
        test.Add("[assembly: System.Diagnostics.CodeAnalysis.SuppressMessage(\"Foam\", \"FOAM215\")]", "Suppressions.cs");
        var suppressed = test.Run();
        test.Remove("Suppressions.cs");
        var restored = test.Run();

        // assert
        Assert.Collection(suppressed.GeneratorDiagnostics,
            issue => Assert.Equal(("FOAM215", true), (issue.Id, issue.IsSuppressed)),
            issue => Assert.Equal(("FOAM201", false), (issue.Id, issue.IsSuppressed)));
        Assert.Equal(("FOAM215", false), (Assert.Single(restored.GeneratorDiagnostics).Id, restored.GeneratorDiagnostics[0].IsSuppressed));
    }

    [Fact]
    public void Generate_Should_RefreshFallbackError_When_PrecedingErrorBecomesAWarning()
    {
        // arrange
        var test = CreateEarlierErrorTest();
        Assert.Equal("FOAM215", Assert.Single(test.Run().GeneratorDiagnostics).Id);
        var options = test.Compilation.Options;

        // act
        test.SetOptions(options.WithSpecificDiagnosticOptions(options.SpecificDiagnosticOptions.SetItem("FOAM215", ReportDiagnostic.Warn)));
        var downgraded = test.Run();
        test.SetOptions(options);
        var restored = test.Run();

        // assert
        Assert.Collection(downgraded.GeneratorDiagnostics,
            issue => Assert.Equal(("FOAM215", DiagnosticSeverity.Warning), (issue.Id, issue.Severity)),
            issue => Assert.Equal(("FOAM201", DiagnosticSeverity.Error), (issue.Id, issue.Severity)));
        Assert.Equal("FOAM215", Assert.Single(restored.GeneratorDiagnostics).Id);
    }

    [Fact]
    public async Task Generate_Should_KeepRejectionDiagnostics_When_AHostSuppressorIsAddedAndRemoved()
    {
        // arrange
        var test = CreateEarlierErrorTest();
        const string source = "class Spare { private int _unused; }";
        test.Add(source, "Spare.cs");
        var before = test.Run();

        // act
        test.Replace("Spare.cs", source.Replace("_unused", "_stillUnused"));
        var edited = test.Run();
        var withSuppressor = await RunWithSuppressor(edited.Output);
        var withoutSuppressor = test.Run();
        var fresh = test.RunFresh();

        // assert
        Assert.Equal("FOAM215", Assert.Single(before.GeneratorDiagnostics).Id);
        Assert.Equal("FOAM215", Assert.Single(edited.GeneratorDiagnostics).Id);
        Assert.Equal("FOAM215", Assert.Single(withoutSuppressor.GeneratorDiagnostics).Id);
        Assert.Equal("FOAM215", Assert.Single(fresh.GeneratorDiagnostics).Id);
        await AssertFreshParity(fresh, edited);
        await AssertFreshParity(fresh, withoutSuppressor);
        Assert.Contains(withSuppressor, issue => issue.Id == "CS0169" && issue.IsSuppressed);
        Assert.DoesNotContain(withSuppressor, issue => issue.Id == "FOAM215");
        Assert.Contains(withoutSuppressor.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == "CS0169" && !issue.IsSuppressed);
        Assert.Contains(await RunWithSuppressor(fresh.Output), issue => issue.Id == "CS0169" && issue.IsSuppressed);

        static Task<ImmutableArray<Diagnostic>> RunWithSuppressor(Compilation output)
            => output.WithAnalyzers([new RejectionHostSuppressor()], new CompilationWithAnalyzersOptions(
                options: new AnalyzerOptions([]), onAnalyzerException: null, concurrentAnalysis: true,
                logAnalyzerExecutionTime: false, reportSuppressedDiagnostics: true))
                .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
    }

#pragma warning disable RS1036, RS1041 // Test-only suppressor, loaded directly by the test host.
    [DiagnosticAnalyzer(LanguageNames.CSharp)]
    private sealed class RejectionHostSuppressor : DiagnosticSuppressor
    {
        private static readonly SuppressionDescriptor s_compilerWarning = new("TEST001", "CS0169", "Test host suppression");
        private static readonly SuppressionDescriptor s_foamRejection = new("TEST002", "FOAM215", "Test generator rejection independence");

        public override ImmutableArray<SuppressionDescriptor> SupportedSuppressions => [s_compilerWarning, s_foamRejection];

        public override void ReportSuppressions(SuppressionAnalysisContext context)
        {
            foreach (var diagnostic in context.ReportedDiagnostics)
            {
                var descriptor = diagnostic.Id == s_compilerWarning.SuppressedDiagnosticId ? s_compilerWarning : s_foamRejection;
                context.ReportSuppression(Suppression.Create(descriptor, diagnostic));
            }
        }
    }

#pragma warning restore RS1036, RS1041

    private static ImmutableArray<PlanNodeEmissionInfo> Rejections(RunResult run)
        => [.. run.Result.TrackedSteps["Foam.Root.PlanNodeDraft"].SelectMany(step => step.Outputs)
            .Where(output => output.Reason != IncrementalStepRunReason.Removed)
            .Select(output => ((PlanNodeEmissionDraftInfo)output.Value).Output)
            .Where(emission => emission.Rejection is not null)];

    private static CompilationTest CreateEarlierErrorTest()
    {
        var test = new CompilationTest("""
            using Foam;
            [Step] public sealed partial record Read(int Value) { private Result<int> Execute() => Flow.Ok(Value); }
            """);
        test.Add("""
            using Foam;
            [Step] public sealed partial record Rejected { private IStep<int> Execute() => new Read(1) { Value = 42 }; }
            """, "Rejected.cs");
        test.SetOptions(test.Compilation.Options.WithReportSuppressedDiagnostics(true));
        return test;
    }

    private static CompilationTest CreateInferredCallTest(string tail)
    {
        var test = new CompilationTest(InferredCallLeaves);
        test.Add(InferredCallComposition("Edited", tail), "Edited.cs");
        test.Add(InferredCallComposition("Unrelated", tail) + "\n" + InferredCallComposition("Neighbour", tail).Replace("using Foam; ", ""),
            "Unrelated.cs");
        return test;
    }

    private static string InferredCallComposition(string name, string tail, int value = 0)
        => $"using Foam; [Step] public partial record {name} {{ private IStep<int> Execute() => Steps.A({value}).{tail}; }}";
}
