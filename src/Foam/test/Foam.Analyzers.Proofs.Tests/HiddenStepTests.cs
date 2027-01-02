using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class HiddenStepTests
{
    private const string Plain = "Rename(project, Name)!";
    private const string Cast = "((IStep<Project>)Rename(project, Name))!";
    private const string Chain = "Ok(project).Then(p => Rename(p, Name))!";
    private const string WithResource = "Provide(Rename(project, Name), new object())!";
    private const string As = "(Rename(project, Name) as IStep<Project>)!";
    private const string ArrayElement = "new IStep<Project>[] { Rename(project, Name) }[0]";
    private const string TupleItem = "((IStep<Project>)Rename(project, Name), 1).Item1";
    private const string Nested = "((IStep<Project>)(((IStep<Project>)(Rename(project, Name)!))!))!";

    private const string Library = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public sealed record Project(int Id, string Name, bool IsWritable);
        public sealed record AccessDenied(int Id);
        public sealed record NameTaken(string Name);
        public sealed class Writable;

        public static partial class S
        {
            [Step] public readonly partial record struct GetProjectById(int Id)
            {
                private Project Execute() => new(Id, "Draft", Id == 1);
            }

            [Step] public sealed partial record CanWrite([Ensures<Writable>] Project Project)
            {
                private static bool IsWritable([Proves<Writable>] Project project) => project.IsWritable;

                private IStep<Unit> Execute() => IsWritable(Project) ? Ok() : Error(new AccessDenied(Project.Id));
            }

            [Step] public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
            {
                private Result<Project> Execute()
                    => Name == "Taken" ? Error(new NameTaken(Name)) : Ok(Project with { Name = Name });
            }
        }
        """;

    public static MatrixTheoryData<string, bool> SuppressedCalls
        => new([Plain, Cast, Chain, WithResource, Nested], [false, true]);

    public static MatrixTheoryData<string, bool> OtherHiddenCalls
        => new(
            [
                "new Holder { Child = Rename(project, Name) }.Child",
                "new System.Collections.Generic.List<IStep<Project>> { Rename(project, Name) }[0]",
                "((IStep<Project>[])[Rename(project, Name)])[0]",
                "(new Holder { Child = Rename(project, Name) }?.Child)!",
                "((IStep<Project>?)Rename(project, Name) ?? Stored.Field)!",
                "new IStep<Project>[] { Id == 1 ? Rename(project, Name) : Stored.Field }[0]",
                "new IStep<Project>[] { Id switch { 1 => Rename(project, Name), _ => Stored.Field } }[0]",
                "new IStep<Project>[] { new S.Rename(project, Name) }[0]",
                "((IStep<Project>)new S.Rename[] { new(project, Name) }[0])!",
                "new IStep<Project>[] { Stored.Template with { Project = project, Name = Name } }[0]",
                "new Forwarded(Rename(project, Name))",
                ArrayElement + ".Map(value => value)"
            ],
            [false, true]);

    public static MatrixTheoryData<string, bool, bool> UnsupportedCalls
        => new([As, ArrayElement, TupleItem], [false, true], [false, true]);

    [Theory]
    [MemberData(nameof(SuppressedCalls))]
    public void Generate_Should_ReportFOAM401_When_ASuppressedCallIsUnchecked(string call, bool imported)
    {
        // arrange
        var test = CreateTest(Query(call, check: false), ReadLibrary(imported));

        // act
        var run = test.Run();

        // assert
        AssertDiagnostic(run, "FOAM401");
    }

    [Theory]
    [MemberData(nameof(SuppressedCalls))]
    public async Task Generate_Should_RunAndDeclareErrors_When_ASuppressedCallIsChecked(string call, bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var test = CreateTest(Query(call, check: true), library);

        // act
        var run = test.Run();

        // assert
        await AssertCheckedCallAsync(run, library);
    }

    [Theory]
    [MemberData(nameof(UnsupportedCalls))]
    public void Generate_Should_ReportFOAM201_When_AContainerOrAsExpressionHidesTheCall(
        string call,
        bool imported,
        bool check)
    {
        // arrange
        var test = CreateTest(Query(call, check), ReadLibrary(imported));

        // act
        var run = test.Run();

        // assert
        AssertDiagnostic(run, "FOAM201");
    }

    [Theory]
    [MemberData(nameof(OtherHiddenCalls))]
    public void Generate_Should_ReportFOAM201_When_AnOpaqueExpressionCreatesAStep(string call, bool imported)
    {
        // arrange
        var test = CreateTest(Query(call, check: false), ReadLibrary(imported));

        // act
        var run = test.Run();

        // assert
        AssertDiagnostic(run, "FOAM201");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_KeepTheProof_When_TheDoCallbackIsSuppressed(bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var test = CreateTest("GetProjectById(Id).Do(p => CanWrite(p)!).Then(p => Rename(p, Name)!)", library);

        // act
        var run = test.Run();

        // assert
        await AssertCheckedCallAsync(run, library);
    }

    [Theory]
    [InlineData("Stored.Field", "field")]
    [InlineData("Stored.Items[0]", "array")]
    [InlineData("Stored.Maybe!", "property")]
    public async Task Generate_Should_RunAHandwrittenStep_When_TheExpressionOnlyReadsIt(string plan, string name)
    {
        // arrange
        var test = CreateTest(plan, library: null);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal((name, name, name), await ExecuteAsync(run, library: null));
    }

    [Fact]
    public async Task Generate_Should_RunAHandwrittenStep_When_AnAuthorMethodSuppliesTheParameter()
    {
        // arrange
        var test = new CompilationTest(
            """
            using System.Threading.Tasks;
            using Foam;
            using static Foam.Flow;

            namespace App;

            [Step] public sealed partial record Run(IStep<string> Child)
            {
                private IStep<string> Execute() => Child;
            }

            public static class Probe
            {
                public static async Task<string> Execute(int id, string name)
                    => (await new StepExecutor().ExecuteAsync((IStep<string>)new Run(GetStep(name)))).Value;

                private static IStep<string> GetStep(string name) => Ok(name);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(("Launch", "Launch", "Taken"), await ExecuteAsync(run, library: null));
    }

    private static async Task AssertCheckedCallAsync(RunResult run, RunResult? library)
    {
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
        Assert.Equal(("Launch", "AccessDenied", "NameTaken"), await ExecuteAsync(run, library));
        var contract = Assert.Single(
            run.Output.GetTypeByMetadataName("App.Run")!.GetAttributes(),
            static attribute => attribute.AttributeClass?.Name == nameof(StepContractAttribute));
        Assert.Equal(
            ["Projects.AccessDenied", "Projects.NameTaken"],
            contract.ConstructorArguments[0].Values.Select(static item => item.Value!.ToString()).Order());
    }

    private static string Query(string call, bool check)
        => $"from project in GetProjectById(Id) {(check ? "where CanWrite(project)" : "")} "
        + $"from result in {call} select result";

    private static RunResult? ReadLibrary(bool imported)
        => imported ? new CompilationTest(Library, "Projects").Run() : null;

    private static void AssertDiagnostic(RunResult run, string id)
    {
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal((id, DiagnosticSeverity.Error), (error.Id, error.Severity));
        Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity == DiagnosticSeverity.Error));
    }

    private static async Task<(string Allowed, string Denied, string Taken)> ExecuteAsync(
        RunResult run,
        RunResult? library)
    {
        var context = new AssemblyLoadContext(nameof(HiddenStepTests), isCollectible: true);
        try
        {
            if (library is not null)
            {
                Load(context, library);
            }

            var probe = Load(context, run).GetType("App.Probe", throwOnError: true)!.GetMethod("Execute")!;
            return (await Call(1, "Launch"), await Call(2, "Launch"), await Call(1, "Taken"));

            Task<string> Call(int id, string name) => (Task<string>)probe.Invoke(null, [id, name])!;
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

    private static CompilationTest CreateTest(string plan, RunResult? library)
    {
        var test = new CompilationTest(
            $$"""
            using System.Threading.Tasks;
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;

            namespace App;

            [Step] public sealed partial record Run(int Id, string Name)
            {
                private IStep<Project> Execute() => {{plan}};
            }

            public sealed class Holder
            {
                public required IStep<Project> Child { get; init; }
            }

            public sealed record Forwarded(IStep<Project> Next) : IStep<Project>
            {
                private static readonly Plan<Forwarded, Project> s_plan = new(
                    PlanNode.LeafAsync<Forwarded, Project>(
                        static (ref step, _) => new StepExecutor().ExecuteAsync(step.Next),
                        CallContract.Empty,
                        []));

                public IPlan<Project> Plan => s_plan;
            }

            public static class Stored
            {
                public static readonly IStep<Project> Field = Ok(new Project(9, "field", false));
                public static readonly IStep<Project>[] Items = [Ok(new Project(9, "array", false))];
                public static IStep<Project>? Maybe => Ok(new Project(9, "property", false));
                public static S.Rename Template => new(new Project(9, "placeholder", false), "placeholder");
            }

            public static class Probe
            {
                public static async Task<string> Execute(int id, string name)
                {
                    var result = await new StepExecutor().ExecuteAsync((IStep<Project>)new Run(id, name));
                    return result.IsOk ? result.Value.Name : result.Error.Type.Name;
                }
            }
            """,
            reference: library?.EmitReference());
        if (library is null)
        {
            test.Add(Library, "Projects.cs");
        }

        return test;
    }
}
