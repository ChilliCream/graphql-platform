using System.Reflection;
using System.Runtime.Loader;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Binding;
using Foam.Analyzers.Inspectors;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class IfNullTests
{
    private const string Library = """
        using System;
        using System.Collections.Generic;
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public sealed record Project(int Id, string Name);
        public sealed record Missing(string Name);
        public sealed record Unavailable(int Id);
        public sealed record Renamed(string Name);
        public sealed record AccessDenied;
        public sealed class Writable;

        public static class Trace
        {
            public static List<string> Calls { get; } = new();
            public static Failure Error(Missing error) => Flow.Error(error);
            public static Missing Missing(int id)
            {
                Calls.Add($"error {id}");
                return new($"missing {id}");
            }
            public static Missing Throw()
            {
                Calls.Add("error throws");
                throw new InvalidOperationException("error");
            }
        }

        public static partial class S
        {
            [Step] public sealed partial record Find(int Id)
            {
                private Result<Project?> Execute()
                {
                    Trace.Calls.Add($"find {Id}");
                    if (Id == 3)
                    {
                        return Error(new Unavailable(Id));
                    }
                    if (Id == 4)
                    {
                        throw new InvalidOperationException("source");
                    }
                    return Ok<Project?>(Id == 2 ? null : new Project(Id, $"p{Id}"));
                }
            }
            [Step] public sealed partial record Number(int Id)
            {
                private int? Execute() => Id == 2 ? null : Id;
            }
            [Step] public sealed partial record Pair(int Id)
            {
                private (int, string)? Execute() => Id == 2 ? null : (Id, "p");
            }
            [Step] public sealed partial record Create(int Id)
            {
                private Project Execute() => new(Id, $"p{Id}");
            }
            [Step] public sealed partial record GuardedFind([Requires<Writable>] Project Project)
            {
                private Project? Execute() => Project;
            }
            [Step] public sealed partial record Check([Ensures<Writable>] Project? Project)
            {
                private static bool IsWritable([Proves<Writable>] Project? project) => true;

                private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied());
            }
            [Step] public sealed partial record Write([Requires<Writable>] Project Project)
            {
                private string Execute() => $"wrote {Project.Name}";
            }
            [Step] public sealed partial record Keep<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next;
            }
            [Step] public sealed partial record Close
            {
                private void Execute() => Trace.Calls.Add("closed");
            }
        }
        """;

    private const string Lift = ".IfNull(() => Error(Trace.Missing(Id)))";
    private const string Find = "Find(Id)" + Lift;
    private const string Name = ".Map(p => p.Name)";
    private const string GuardedFind = "GuardedFind(p)" + Lift;

    public static TheoryData<string, string, int, string> Plans
        => new()
        {
            { "class present", Find + ".Map(p => p.Name.Length.ToString())", 1, "2" },
            { "class missing", Find + Name, 2, "missing 2" },
            { "struct present", "Number(Id)" + Lift + ".Map(n => (n + 1).ToString())", 1, "2" },
            { "struct missing", "Number(Id)" + Lift + ".Map(n => (n + 1).ToString())", 2, "missing 2" },
            { "tuple present", "Pair(Id)" + Lift + ".Map((id, text) => text + id)", 1, "p1" },
            { "tuple missing", "Pair(Id)" + Lift + ".Map((id, text) => text + id)", 2, "missing 2" },
            { "class query source", "from p in " + Find + " select p.Name", 1, "p1" },
            { "missing class query source", "from p in " + Find + " select p.Name", 2, "missing 2" },
            { "struct query source", "from n in Number(Id)" + Lift + " select (n + 1).ToString()", 1, "2" },
            {
                "missing struct query source",
                "from n in Number(Id)" + Lift + " select (n + 1).ToString()",
                2,
                "missing 2"
            },
            { "private method", "Find(Id).IfNull(() => Error(MissingProject()))" + Name, 2, "private 2" },
            {
                "Then variable",
                "Create(Id).Then(p => Find(p.Id).IfNull(() => Error(new Missing(p.Name))))" + Name,
                2,
                "p2"
            },
            {
                "from/let variables",
                "from value in Create(Id) let label = value.Name + \"!\" "
                    + "from result in Find(value.Id).IfNull(() => Error(new Missing(label + value.Id))) select result.Name",
                2,
                "p2!2"
            },
            {
                "tuple variables",
                "WhenAll(Create(Id), Number(1)).Then((p, n) => "
                    + "Find(p.Id).IfNull(() => Error(new Missing(p.Name + n))))"
                    + Name,
                2,
                "p21"
            },
            {
                "pattern variable",
                "Create(Id).Then(p => p is { Name: var present } "
                    + "? Find(p.Id).IfNull(() => Error(new Missing(present))).Map(found => found.Name) : Ok(\"other\"))",
                2,
                "p2"
            },
            {
                "OrElse variable",
                "Find(3).OrElse(e => e switch { Unavailable unavailable => "
                    + "Find(Id).IfNull(() => Error(new Missing(\"recover \" + unavailable.Id))).Map(p => (Project?)p), _ => e })"
                    + ".Map(p => p?.Name ?? \"null\")",
                2,
                "recover 3"
            },
            {
                "Using variable",
                "Using(Create(Id), p => Find(p.Id).IfNull(() => Error(new Missing(p.Name))), _ => Close())" + Name,
                2,
                "p2"
            },
            {
                "nested lambda",
                "Create(Id).Then(value => Find(value.Id).IfNull(() => Error("
                    + "new Missing(string.Concat(new[] { \"a\" }.Select(present => present + value.Id))))))"
                    + Name,
                2,
                "a2"
            },
            { "conditional arm", "Id > 4 ? Ok(\"other\") : " + Find + Name, 2, "missing 2" },
            { "parenthesized conditional", "(Id > 4 ? Find(1) : Find(Id))" + Lift + Name, 2, "missing 2" },
            { "lift in one arm", "(Id > 4 ? Create(Id) : " + Find + ")" + Name, 2, "missing 2" },
            { "WhenAll child", "WhenAll(" + Find + ", Number(1)).Map((p, n) => p.Name + n)", 1, "p11" },
            { "wrapper child", "Keep(" + Find + ")" + Name, 2, "missing 2" },
            { "wrapper source", "Keep(Find(Id))" + Lift + Name, 2, "missing 2" },
            { "before Finally", Find + ".Finally(Close())" + Name, 2, "missing 2" },
            { "check before", "Find(Id).Do(p => Check(p))" + Lift + ".Then(p => Write(p))", 1, "wrote p1" },
            { "two adjacent lifts", Find + ".Map(p => p.Id == Id ? p : null)" + Lift + Name, 1, "p1" }
        };

    [Theory]
    [MemberData(nameof(Plans))]
    public async Task Generate_Should_LiftTheValue_When_TheFactoryIsInline(
        string site,
        string plan,
        int id,
        string expected)
    {
        foreach (var imported in new[] { false, true })
        {
            var library = ReadLibrary(imported);
            var run = Compile(plan, library).Run(allowAuthoredErrors: true);
            await AssertValidAsync(run);
            var outcomes = await ExecuteAsync(run, library, id);
            Assert.True(outcomes.SequenceEqual(new[] { expected, expected }), $"{site}: {string.Join(", ", outcomes)}");
        }
    }

    [Theory]
    [InlineData("() => Error(new Missing(\"error\"))")]
    [InlineData("static () => Error(new Missing(\"error\"))")]
    [InlineData("(() => (Error(new Missing(\"error\"))))")]
    [InlineData("Failure () => Error(new Missing(\"error\"))")]
    [InlineData("failure: () => Flow.Error(new Missing(\"error\"))")]
    public async Task Generate_Should_AcceptDirectFoamError_When_TheLambdaSpellingVaries(string factory)
    {
        foreach (var imported in new[] { false, true })
        {
            var library = ReadLibrary(imported);
            var run = Compile($"Find(Id).IfNull({factory})" + Name, library).Run(allowAuthoredErrors: true);
            await AssertValidAsync(run);
            Assert.Equal(["error", "error"], await ExecuteAsync(run, library, 2));
        }
    }

    [Theory]
    [InlineData("() => { return Error(new Missing(\"error\")); }")]
    [InlineData("delegate { return Error(new Missing(\"error\")); }")]
    [InlineData("MakeFailure")]
    [InlineData("Stored")]
    [InlineData("() => MakeFailure()")]
    [InlineData("() => Id == 1 ? Error(new Missing(\"one\")) : Error(new Missing(\"two\"))")]
    [InlineData("() => Id switch { 1 => Error(new Missing(\"one\")), _ => Error(new Missing(\"other\")) }")]
    [InlineData("Error(new Missing(\"error\"))")]
    [InlineData("id => Error(new Missing(\"error\"))")]
    [InlineData("async () => Error(new Missing(\"error\"))")]
    [InlineData("() => Ok(1)")]
    [InlineData("() => Trace.Error(new Missing(\"error\"))")]
    public async Task Generate_Should_ReportOnlyFOAM229_When_TheFactoryIsUnsupported(string factory)
    {
        foreach (var imported in new[] { false, true })
        {
            var run = Compile($"Find(Id).IfNull({factory})" + Name, ReadLibrary(imported))
                .Run(allowAuthoredErrors: true);
            var diagnostic = Assert.Single(await run.AnalyzeAsync());
            Assert.Equal(("FOAM229", DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
            var tree = run.Input.SyntaxTrees.Single(static tree => tree.FilePath == "Steps.cs");
            Assert.Equal(
                factory,
                tree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
        }
    }

    [Theory]
    [InlineData(Find + Name, 1, "p1", "find 1")]
    [InlineData(Find + Name, 2, "missing 2", "find 2,error 2")]
    [InlineData(Find + Name, 3, "Unavailable(3)", "find 3")]
    [InlineData(Find + Name, 4, "throws source", "find 4")]
    [InlineData("Find(Id).IfNull(() => Error(Trace.Throw()))" + Name, 1, "p1", "find 1")]
    [InlineData("Find(Id).IfNull(() => Error(Trace.Throw()))" + Name, 2, "throws error", "find 2,error throws")]
    [InlineData(
        "ForEach(new[] { 1, Id, 5 }, id => Find(id).IfNull(() => Error(Trace.Missing(id))))"
            + ".Map(all => all.Length.ToString())",
        2,
        "missing 2",
        "find 1,find 2,error 2")]
    [InlineData(Find + ".Finally(Close())" + Name, 2, "missing 2", "find 2,error 2,closed")]
    public async Task Generate_Should_BuildTheErrorOnceAndOnlyAfterAMissingValue(
        string plan,
        int id,
        string expected,
        string calls)
    {
        foreach (var imported in new[] { false, true })
        {
            var library = ReadLibrary(imported);
            var run = Compile(plan, library).Run(allowAuthoredErrors: true);
            await AssertValidAsync(run);
            Assert.Equal(
                [expected + ":" + calls, expected + ":" + calls, expected + ":" + calls],
                await ExecuteAsync(run, library, id, trace: true));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_ObserveTheSourceAndUseItsReplacement(bool imported)
    {
        var library = ReadLibrary(imported);
        var run = Compile(Find + Name, library).Run(allowAuthoredErrors: true);
        await AssertValidAsync(run);
        Assert.Equal(
            ["missing 1:error 1:Find", "missing 1:error 1:Find"],
            await ExecuteAsync(run, library, 1, trace: true, replace: true));
    }

    [Fact]
    public void Analyze_Should_OmitTheMissingError_When_TheSourceCannotSucceed()
    {
        // arrange
        var compilation = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;

            public sealed record Unavailable;
            public sealed record Missing;

            [Step]
            public sealed partial record Job
            {
                private IStep<string> Execute()
                    => Ok<string?>(null).Do<string?, Result<Unit>>(_ => Error(new Unavailable()))
                        .IfNull(() => Error(new Missing()));
            }
            """).Compilation;
        var cancellationToken = TestContext.Current.CancellationToken;
        var tree = compilation.SyntaxTrees.Single();
        var model = compilation.GetSemanticModel(tree);
        var step = Assert.Single(DeclarationInspector.FindCandidates(tree.GetRoot(cancellationToken)));
        var inspector = new DeclarationInspector(
            new FactoryUsingResolver(compilation, default, cancellationToken),
            new OverloadBinder(compilation, declarations: null));
        inspector.TryHandle(KnownTypeSymbols.GetOrCreate(compilation), step, model, cancellationToken, out var info);
        var inspection = Assert.IsType<InspectionInfo>(info);
        var plan = new BoundPlan(inspection.Declaration!, default);

        // act
        var analysis = new PlanAnalysis(plan, cancellationToken).Analyze(out var canSucceed);

        // assert
        Assert.False(canSucceed);
        Assert.Empty(analysis.Diagnostics);
        Assert.Equal(["global::Unavailable"], analysis.Output.Contract.Errors.ToArray());
    }

    [Theory]
    [InlineData(Find + Name, "Projects.Missing,Projects.Unavailable", "missing 2")]
    [InlineData(
        "Find(Id).Then(project => project switch "
            + "{ { } value => Ok(value), null when Id == 2 => Error(new Missing(\"missing 2\")), "
            + "_ => Error(new Renamed(\"name\")) })"
            + Name,
        "Projects.Missing,Projects.Renamed,Projects.Unavailable",
        "missing 2")]
    [InlineData(Find + ".OrElse(e => e switch { Missing => Create(Id), _ => e })" + Name, "Projects.Unavailable", "p2")]
    [InlineData(
        Find + ".MapError(e => e switch { Missing error => new Renamed(error.Name), _ => e })" + Name,
        "Projects.Renamed,Projects.Unavailable",
        "renamed missing 2")]
    public async Task Generate_Should_IncludeOrTranslateTheMissingError(string plan, string errors, string result)
    {
        foreach (var imported in new[] { false, true })
        {
            var library = ReadLibrary(imported);
            var run = Compile(plan, library).Run(allowAuthoredErrors: true);
            await AssertValidAsync(run);
            var contract = Assert.Single(
                run.Output.GetTypeByMetadataName("App.Run")!.GetAttributes(),
                static item => item.AttributeClass?.Name == nameof(StepContractAttribute));
            Assert.Equal(
                errors.Split(','),
                contract.ConstructorArguments[0].Values.Select(static value => value.Value!.ToString()).Order());
            Assert.Equal([result, result], await ExecuteAsync(run, library, 2));
        }
    }

    [Theory]
    [InlineData(Find + ".OrElse(e => e switch { Unavailable => Create(Id) })" + Name, "FOAM310")]
    [InlineData(Find + ".Then(p => Write(p))", "FOAM401")]
    [InlineData("Create(Id).Then(p => " + GuardedFind + ")" + Name, "FOAM401")]
    [InlineData("Create(Id).Then(p => Keep(" + GuardedFind + "))" + Name, "FOAM401")]
    [InlineData("Create(Id).Then(p => Id > 3 ? Create(Id) : " + GuardedFind + ")" + Name, "FOAM401")]
    [InlineData("from p in Create(Id) let hidden = " + GuardedFind + " select p.Name", "FOAM205")]
    [InlineData("Create(Id).Map(p => " + GuardedFind + ").Map(_ => \"hidden\")", "FOAM205")]
    [InlineData(
        "Create(Id).Then(p => Find(Id).IfNull(() => Error(new Missing("
            + "new StepExecutor().ExecuteAsync((IStep<string>)Write(p)).Result.Value))))"
            + Name,
        "FOAM207")]
    public async Task Generate_Should_ReportTheExistingFailure_When_TheLiftDoesNotMakeThePlanValid(
        string plan,
        string id)
    {
        foreach (var imported in new[] { false, true })
        {
            var run = Compile(plan, ReadLibrary(imported)).Run(allowAuthoredErrors: true);
            Assert.Contains(
                await run.AnalyzeAsync(),
                issue => issue.Id == id && issue.Severity == DiagnosticSeverity.Error);
        }
    }

    [Theory]
    [InlineData("Find(Id).Map(p => p.Name.Length.ToString())", "CS8602")]
    [InlineData("Create(Id)" + Lift + Name, "CS8620")]
    [InlineData("Number(Id).Map(n => n ?? 0)" + Lift + ".Map(n => n.ToString())", "CS0452", "CS0037")]
    public async Task Generate_Should_LeaveNullabilityErrorsToCSharp(string plan, params string[] ids)
    {
        foreach (var imported in new[] { false, true })
        {
            var run = Compile(plan, ReadLibrary(imported)).Run(allowAuthoredErrors: true);
            var diagnostics = run.Output.GetDiagnostics(TestContext.Current.CancellationToken);
            foreach (var id in ids)
            {
                Assert.Contains(diagnostics, issue => issue.Id == id);
            }
            Assert.DoesNotContain(await run.AnalyzeAsync(), static issue => issue.Id == "FOAM229");
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_StopAfterTheFirstFailure_When_TwoLiftsAreAdjacent(bool imported)
    {
        var library = ReadLibrary(imported);
        var run = Compile(Find + ".IfNull(() => Error(Trace.Missing(Id + 10)))" + Name, library).Run();
        Assert.Empty(await run.AnalyzeAsync());
        var warning = Assert.Single(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Severity >= DiagnosticSeverity.Warning);
        Assert.Equal("CS8620", warning.Id);
        Assert.Equal(
            ["missing 2:find 2,error 2", "missing 2:find 2,error 2", "missing 2:find 2,error 2"],
            await ExecuteAsync(run, library, 2, trace: true));
    }

    [Fact]
    public async Task Generate_Should_LeaveAnUnconstrainedTypeToCSharp()
    {
        var run = new CompilationTest(
            """
            using Foam;

            static class Caller
            {
                public static IStep<T> Lift<T>(IStep<T?> source) => source.IfNull(() => Flow.Error(1));
            }
            """).Run(allowAuthoredErrors: true);
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static issue => issue.Id == "CS0452");
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public void Generate_Should_CopyTheErrorExpression_When_TheValueIsMissing()
    {
        var run = Compile(Find + Name, library: null).Run();
        run.AssertValid();
        var generated = run.GetSource("Foam.PlanNodes.App.Run.0");
        Assert.Contains("Trace.Missing(", generated, StringComparison.Ordinal);
        Assert.DoesNotContain(".IfNull(", generated, StringComparison.Ordinal);
        Assert.DoesNotContain("Func<global::Foam.Failure>", generated, StringComparison.Ordinal);
    }

    private static async Task AssertValidAsync(RunResult run)
    {
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static async Task<string[]> ExecuteAsync(
        RunResult run,
        RunResult? library,
        int id,
        bool trace = false,
        bool replace = false)
    {
        var context = new AssemblyLoadContext(nameof(IfNullTests), isCollectible: true);
        try
        {
            if (library is not null)
            {
                Load(context, library);
            }

            var method = Load(context, run).GetType("App.Run", throwOnError: true)!.GetMethod("Probe")!;
            return await (Task<string[]>)method.Invoke(null, [id, trace, replace])!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var image = new MemoryStream();
        var emit = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        image.Position = 0;
        return context.LoadFromStream(image);
    }

    private static RunResult? ReadLibrary(bool imported)
        => imported ? new CompilationTest(Library, "Projects").Run() : null;

    private static CompilationTest Compile(string plan, RunResult? library)
    {
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Linq;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Testing;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;

            namespace App;

            [Step] public sealed partial record Run(int Id)
            {
                private IStep<string> Execute() => {{plan}};
                private Missing MissingProject() => new($"private {Id}");
                private static Failure MakeFailure() => Error(new Missing("error"));
                private static Func<Failure> Stored => MakeFailure;

                public static async Task<string[]> Probe(int id, bool trace, bool replace)
                {
                    var step = new Run(id);
                    var log = new CallLog();
                    var runtime = replace
                        ? new StepRuntime([log], [Projects.S.Find.Replace(static (_, _) => new((Project?)null))])
                        : new StepRuntime(log);
                    var walked = Plan.RewriteWithoutCompiledMethods();
                    if (!Plan.Root.HasCompiledMethod || walked.Root.HasCompiledMethod)
                    {
                        throw new InvalidOperationException("Expected distinct compiled and walked plans.");
                    }
                    var compiled = await Observe(() => runtime.RunAsync(Plan, step, default));
                    var interpreted = await Observe(() => runtime.RunAsync(walked, step, default));
                    if (!trace || replace)
                    {
                        return [compiled, interpreted];
                    }
                    return [compiled, interpreted, await Observe(() => new StepExecutor().ExecuteAsync(step.Execute()))];

                    async Task<string> Observe(Func<ValueTask<Result<string>>> action)
                    {
                        Trace.Calls.Clear();
                        var start = log.Calls.Length;
                        string outcome;
                        try
                        {
                            var result = await action();
                            outcome = result.IsOk ? result.Value : result.Error.Value switch
                            {
                                Missing error => error.Name,
                                Unavailable error => $"Unavailable({error.Id})",
                                Renamed error => "renamed " + error.Name,
                                var error => error.ToString()!
                            };
                        }
                        catch (InvalidOperationException error)
                        {
                            outcome = "throws " + error.Message;
                        }
                        return outcome + (trace ? ":" + string.Join(",", Trace.Calls) : "")
                            + (replace ? ":" + string.Join(",", log.Calls.Skip(start).Select(call => call.GetType().Name)) : "");
                    }
                }
            }
            """,
            reference: library?.EmitReference(),
            withTesting: true,
            withImplementationOutput: true);
        if (library is null)
        {
            test.Add(Library, "Projects.cs");
        }

        return test;
    }
}
