using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class OwnerTypeParameterCallTests
{
    [Theory]
    [InlineData("ForEach", "Same(Same(l))")]
    [InlineData("ParallelForEach", "Same(Same(l))")]
    [InlineData("ForEach", "Same(Same(l))", "@class")]
    [InlineData("ParallelForEach", "Same(Same(l))", "@class")]
    [InlineData("ForEach", "Same(Same(l))", "T", true)]
    [InlineData("ParallelForEach", "Same(Same(l))", "T", true)]
    [InlineData("ForEach", "Keep(Same(l), 2)")]
    [InlineData("ParallelForEach", "Keep(Same(l), 2)")]
    public async Task Generate_Should_ReportOnlyFOAM206_When_AGroupedNestedCallCannotUseTheOwnerType(
        string loop,
        string call,
        string parameter = "T",
        bool nullableResult = false)
    {
        // arrange
        var test = Create(
            $"Child.Then(kept => {loop}(new[] {{ 1 }}, l => {call}).Map(_ => kept))",
            "local",
            parameter,
            nullableResult);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var cancellationToken = TestContext.Current.CancellationToken;
        var diagnostics = await run.AnalyzeAsync();

        // assert
        var issue = Assert.Single(diagnostics);
        Assert.Equal<Diagnostic>(run.GeneratorDiagnostics, diagnostics);
        Assert.Equal("FOAM206", issue.Id);
        Assert.Equal(call, issue.Location.SourceTree!.GetText(cancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(cancellationToken)
                .Where(static item => item.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("ForEach", "local")]
    [InlineData("ParallelForEach", "local")]
    [InlineData("ForEach", "source")]
    [InlineData("ParallelForEach", "source")]
    [InlineData("ForEach", "metadata")]
    [InlineData("ParallelForEach", "metadata")]
    [InlineData("ForEach", "local", "Keep(l, 2)")]
    [InlineData("ParallelForEach", "local", "Keep(l, 2)")]
    public async Task Generate_Should_Build_When_TheLoopItemHasTheOwnerType(
        string loop,
        string reference,
        string call = "Same(l)")
    {
        // arrange
        var test = Create($"Child.Then(v => {loop}(new[] {{ v }}, l => {call}).Map(items => items[0]))", reference);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("ForEach", "source")]
    [InlineData("ParallelForEach", "source")]
    [InlineData("ForEach", "metadata")]
    [InlineData("ParallelForEach", "metadata")]
    public async Task Generate_Should_Build_When_TheReferencedFactoryBindsTheNestedCall(string loop, string reference)
    {
        // arrange
        var test = Create($"Child.Then(kept => {loop}(new[] {{ 1 }}, l => Same(Same(l))).Map(_ => kept))", reference);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static CompilationTest Create(
        string body,
        string reference,
        string parameter = "T",
        bool nullableResult = false)
    {
        var result = nullableResult ? $"{parameter}?" : parameter;
        var leaves = $$"""
            using System.Threading.Tasks;
            using Foam;
            namespace Library;

            public static partial class S
            {
                [Step] public partial record Same<{{parameter}}>({{parameter}} Value)
                {
                    private ValueTask<{{result}}> Execute() => new(Value);
                }

                [Step] public partial record Keep<{{parameter}}, TOther>({{parameter}} Value, TOther Other)
                {
                    private ValueTask<{{parameter}}> Execute() => new(Value);
                }
            }
            """;
        var library = reference == "local" ? null : new CompilationTest(leaves, "Library").Run();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            using static Library.SExtensions;
            namespace App;

            [Step] public partial record Gen<{{parameter}}>(IStep<{{parameter}}> Child)
            {
                private IStep<{{parameter}}> Execute() => {{body}};
            }
            """,
            reference: reference == "metadata"
                ? library!.EmitReference(metadataOnly: true)
                : library?.Output.ToMetadataReference(),
            withImplementationOutput: true);
        if (library is null)
        {
            test.Add(leaves, "Leaves.cs");
        }
        return test;
    }
}
