using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class WholeErrorProjectionTests
{
    private const string Source = """
        using System;
        using System.Collections.Generic;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        namespace Demo;

        public record Missing;
        public record Gone;
        public static partial class S
        {
            [Step] public partial record Load(int Id)
            {
                private Result<int> Execute() => Id < 0 ? Error(new Missing()) : Ok(Id);
            }
        }
        """;

    [Theory]
    [InlineData(
        "S.Load(Id).Map(x => (x, new Local(x)))",
        "OrElse(e => e switch { Missing => Ok(default((int, Local))), _ => e }).Map(t => t.Item1)",
        "(x, new Local(x))",
        "Local")]
    [InlineData(
        "S.Load(Id).Map(x => new List<Local> { new(x) })",
        "OrElse(e => e switch { Missing => Ok(new List<Local>()), _ => e }).Map(t => t.Count)",
        "new List<Local> { new(x) }",
        "Local")]
    [InlineData(
        "S.Load(Id).Map(x => new[] { new Local(x) })",
        "OrElse(e => e switch { Missing => Ok(Array.Empty<Local>()), _ => e }).Map(t => t.Length)",
        "new[] { new Local(x) }",
        "Local")]
    [InlineData(
        "(from x in S.Load(Id) select new Local(x))",
        "OrElse(e => e switch { Missing => Ok(new Local(0)), _ => e }).Map(t => t.Value)",
        "new Local(x)",
        "Local")]
    [InlineData(
        "S.Load(Id).Map(x => new Outer.Inner(x))",
        "OrElse(e => e switch { Missing => Ok(new Outer.Inner(0)), _ => e }).Map(t => t.Value)",
        "new Outer.Inner(x)",
        "Outer")]
    [InlineData(
        "S.Load(Id).Map(x => (x, new Local(x)))",
        "MapError(e => e switch { Missing => new Gone(), _ => e }).Map(t => t.Item1)",
        "(x, new Local(x))",
        "Local")]
    [InlineData(
        "(from x in S.Load(Id) let t = new Local(x) select t)",
        "OrElse(e => e switch { Missing => Ok(new Local(0)), _ => e }).Map(t => t.Value)",
        "new Local(x)",
        "Local")]
    [InlineData(
        "(from x in S.Load(Id) let t = new Local(x) select t.Value)",
        "OrElse(_ => Ok(0))",
        "new Local(x)",
        "Local")]
    public void Generate_Should_RejectTheProjection_When_ItUsesAFileLocalType(
        string projection,
        string continuation,
        string site,
        string fileLocalType)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                file record Local(int Value);
                file static class Outer { public record Inner(int Value); }
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{projection}}.{{continuation}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains($"file-local type 'global::Demo.{fileLocalType}'", issue.GetMessage());
        Assert.Contains("Use a named type visible outside this file.", issue.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Same(tree, issue.Location.SourceTree);
        Assert.Equal(site, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RunTheCompiledAndWalkedPlans_When_RecoveryPreservesANameableValue(bool useAlias)
    {
        // arrange
        var library = useAlias
            ? new CompilationTest("namespace Payload; public record Box(int Value);", name: "Payload").Run()
            : null;
        var expression = useAlias
            ? "(from x in S.Load(Id) select new AL::Payload.Box(x))"
                + ".OrElse(e => e switch { Missing => Ok(new AL::Payload.Box(0)), _ => e }).Map(t => t.Value)"
            : "S.Load(Id).Map(x => (x, x + 1))"
                + ".OrElse(e => e switch { Missing => Ok((0, 1)), _ => e }).Map(t => t.Item1)";
        var test = new CompilationTest(
            (useAlias ? "extern alias AL;\n" : "")
                + Source
                + $$"""

                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => {{expression}};

                    public static async Task<int[]> ExecuteBothAsync(int id)
                    {
                        var step = new Read(id);
                        var compiled = await StepRuntime.Default.RunAsync(Plan, step, default);
                        var walked = await StepRuntime.Default.RunAsync(
                            Plan.RewriteWithoutCompiledMethods(), step, default);
                        return [Plan.Root.HasCompiledMethod ? 1 : 0, compiled.Value, walked.Value];
                    }
                }
                """,
            reference: library?.EmitReference().WithAliases(["AL"]));
        var context = new AssemblyLoadContext(nameof(WholeErrorProjectionTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            run.AssertValid();
            if (library is not null)
            {
                Load(context, library);
            }

            var read = Load(context, run).GetType("Demo.Read", throwOnError: true)!;
            var execute = read.GetMethod("ExecuteBothAsync")!;
            var success = await (Task<int[]>)execute.Invoke(null, [42])!;
            var recovered = await (Task<int[]>)execute.Invoke(null, [-1])!;

            // assert
            Assert.Equal([1, 42, 42], success);
            Assert.Equal([1, 0, 0], recovered);
        }
        finally
        {
            context.Unload();
        }
    }

    [Theory]
    [InlineData(
        "Map<int, (int, Local)>",
        "x => (x, new Local(x))",
        "(x, new Local(x))",
        ".MapError(e => e switch { Missing => new Gone(), _ => e }).Map(t => t.Item1)",
        "Local")]
    [InlineData("Map<int, (int, Local)>", "x => (x, new Local(x))", "(x, new Local(x))", ".Map(t => t.Item1)", "Local")]
    [InlineData(
        "Map<int, (int, Local)>",
        "x => (x, new Local(x))",
        "(x, new Local(x))",
        ".OrElse(e => e switch { Missing => Ok(default((int, Local))), _ => e }).Map(t => t.Item1)",
        "Local")]
    [InlineData(
        "Map<int, List<Local>>",
        "x => new List<Local> { new(x) }",
        "new List<Local> { new(x) }",
        ".Map(t => t.Count)",
        "Local")]
    [InlineData(
        "Map<int, Local[]>",
        "x => new[] { new Local(x) }",
        "new[] { new Local(x) }",
        ".Map(t => t.Length)",
        "Local")]
    [InlineData("Map", "Outer.Inner (x) => new Outer.Inner(x)", "new Outer.Inner(x)", ".Map(t => t.Value)", "Outer")]
    [InlineData(
        "Map",
        "Local? (x) => { return new Local(x); }",
        "{ return new Local(x); }",
        ".Map(t => t!.Value)",
        "Local")]
    public void Generate_Should_ReportAtTheProjection_When_AnExplicitMapTypeIsFileLocal(
        string map,
        string lambda,
        string site,
        string continuation,
        string fileLocalType)
    {
        // arrange
        var test = new CompilationTest(
            Source
                + $$"""

                file record Local(int Value);
                file static class Outer { public record Inner(int Value); }
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => S.Load(Id).{{map}}({{lambda}}){{continuation}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains($"file-local type 'global::Demo.{fileLocalType}'", issue.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Same(tree, issue.Location.SourceTree);
        Assert.Equal(site, tree.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Contains(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.RejectedPlan.Demo.Read.0.g.cs");
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            static source => source.HintName == "Foam.PlanNodes.Demo.Read.0.g.cs");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_RunBothPlans_When_AnExplicitMapTypeCanBeNamed(bool useAlias)
    {
        // arrange
        var library = useAlias
            ? new CompilationTest("namespace Payload; public record Box(int Value);", name: "Payload").Run()
            : null;
        var box = useAlias ? "AL::Payload.Box" : "Box";
        var test = new CompilationTest(
            (useAlias ? "extern alias AL;\n" : "")
                + Source
                + $$"""

                public record Box(int Value);
                [Step] public partial record Read(int Id)
                {
                    private IStep<int> Execute() => S.Load(Id).Map<int, {{box}}>(x => new {{box}}(x)).Map(t => t.Value);

                    public static async Task<int[]> ExecuteBothAsync()
                    {
                        var step = new Read(42);
                        var compiled = await StepRuntime.Default.RunAsync(Plan, step, default);
                        var walked = await StepRuntime.Default.RunAsync(
                            Plan.RewriteWithoutCompiledMethods(), step, default);
                        return [Plan.Root.HasCompiledMethod ? 1 : 0, compiled.Value, walked.Value];
                    }
                }
                """,
            reference: library?.EmitReference().WithAliases(["AL"]));
        var context = new AssemblyLoadContext(nameof(WholeErrorProjectionTests), isCollectible: true);

        try
        {
            // act
            var run = test.Run();
            run.AssertValid();
            if (library is not null)
            {
                Load(context, library);
            }

            var read = Load(context, run).GetType("Demo.Read", throwOnError: true)!;
            var values = await (Task<int[]>)read.GetMethod("ExecuteBothAsync")!.Invoke(null, null)!;

            // assert
            Assert.Equal([1, 42, 42], values);
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var result = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }
}
