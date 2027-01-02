using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class OkStepTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public sealed record Project(int Id);
        public sealed record Denied;
        public sealed record Missing;
        public sealed class Writable;

        public static partial class S
        {
            [Step]
            public sealed partial record Load(int Id)
            {
                private Project Execute() => new(Id);
            }

            [Step]
            public sealed partial record Deny(int Id)
            {
                private Result<Project> Execute() => Error(new Denied());
            }

            [Step]
            public sealed partial record Forward(IStep<Project> Next)
            {
                private IStep<Project> Execute() => Next;
            }

            [Step]
            public sealed partial record ObjectInput(object Value)
            {
                private object Execute() => Value;
            }

            [Step]
            public sealed partial record ResultInput(Result<Project> Value)
            {
                private int Execute() => 1;
            }

            [Step]
            public sealed partial record CanWrite([Ensures<Writable>] Project Project)
            {
                private static bool Check([Proves<Writable>] Project project) => project.Id > 0;
                private IStep<Unit> Execute() => Check(Project) ? Ok() : Error(new Denied());
            }

            [Step]
            public sealed partial record Write([Requires<Writable>] Project Project)
            {
                private Project Execute() => Project;
            }
        }
        """;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task Generate_Should_RequireTheGuard_When_TheBranchRunsAConvertedStep(bool referenced, bool explicitOk)
    {
        // arrange
        var call = explicitOk ? "Ok(Write(project))" : "Write(project)";
        var assembly = referenced ? new CompilationTest(Library, "Projects").Run() : null;
        var uncheckedPlan = $"Load(Id).Then(project => Id == 1 ? {call} : Ok(project))";
        var checkedPlan = $"Load(Id).Do(project => CanWrite(project)).Then(project => Id == 1 ? {call} : Ok(project))";

        // act
        var guarded = Compile(checkedPlan, assembly);
        var unguarded = Compile(uncheckedPlan, assembly);

        // assert
        guarded.AssertValid();
        Assert.Empty(await guarded.AnalyzeAsync());
        Assert.Single(await unguarded.AnalyzeAsync(), static diagnostic => diagnostic.Id == "FOAM401");
    }

    public static MatrixTheoryData<(string Plan, string? Error), bool> GuardedPaths
        => new(
            [
                (
                    "Load(Id).Then(project => (Id == 0 ? Ok(CanWrite(project)) : Ok()).Then(_ => Write(project)))",
                    "FOAM401"),
                (
                    "Load(Id).Then(project => "
                        + "(Id == 0 ? Ok(CanWrite(project)) : Error(new Denied())).Then(_ => Write(project)))",
                    null),
                ("Ok(Write(new Project(Id)))", "FOAM401"),
                ("Load(Id).Then(project => When(Id == 0, Ok(CanWrite(project))).Then(_ => Write(project)))", "FOAM401"),
                ("Load(Id).Map(project => (object)Ok(Write(project))).Map(_ => new Project(Id))", "FOAM205"),
                (
                    "from project in Load(Id) "
                        + "select project switch { { Id: 1 } => Ok(Write(project)), _ => Error(new Missing()) }",
                    "FOAM401"),
                (
                    "from project in Load(Id) where CanWrite(project) "
                        + "select project switch { { Id: 1 } => Ok(Write(project)), _ => Error(new Missing()) }",
                    null),
                ("from project in Load(Id) select Ok(Write(project))", "FOAM401"),
                ("from project in Load(Id) select Id == 0 ? Write(project) : Ok(project)", "FOAM401"),
                ("from project in Load(Id) where CanWrite(project) select Id == 0 ? Write(project) : Ok(project)", null)
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(GuardedPaths))]
    public async Task Generate_Should_KeepTheGuard_When_AResultRoutesExecution(
        (string Plan, string? Error) row,
        bool referenced)
    {
        // arrange
        var assembly = referenced ? new CompilationTest(Library, "Projects").Run() : null;
        var run = Compile(row.Plan, assembly);

        // act
        var diagnostics = await run.AnalyzeAsync();

        // assert
        if (row.Error is null)
        {
            run.AssertValid();
            Assert.Empty(diagnostics);
        }
        else
        {
            Assert.Equal(row.Error, Assert.Single(diagnostics).Id);
        }
    }

    [Theory]
    [InlineData("implicit", "int", "int", "step.Id", "Id")]
    [InlineData("explicit", "int", "int", "step.Id", "Id")]
    [InlineData("implicit", "(int A, int B)", "(int, int)", "(step.Id, 2)", "(Id, 2)")]
    [InlineData("implicit", "(object A, int B)", "(dynamic, int)", "((object)step.Id, 2)", "(Id, 2)")]
    [InlineData("explicit", "string?", "string", "step.Id.ToString()", "null")]
    public void Generate_Should_KeepTheAuthoredConversion_When_ItAlreadyReturnsTheSameResult(
        string kind,
        string value,
        string result,
        string outcome,
        string execute)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;

            namespace Example;

            [Step]
            internal sealed partial record Load(int Id)
            {
                private {{value}} Execute() => {{execute}};
                public static {{kind}} operator Result<{{result}}>(Load step) => Ok({{outcome}});
            }
            """,
            reference: result.Contains("dynamic", StringComparison.Ordinal)
                ? MetadataReference.CreateFromFile(
                    typeof(System.Runtime.CompilerServices.DynamicAttribute).Assembly.Location)
                : null,
            withImplementationOutput: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var member = Assert.Single(
            run.Output.GetTypeByMetadataName("Example.Load")!.GetMembers(),
            static member => member is IMethodSymbol { MethodKind: MethodKind.Conversion });
        Assert.Equal("Steps.cs", member.DeclaringSyntaxReferences.Single().SyntaxTree.FilePath);
    }

    [Fact]
    public async Task Analyze_Should_ReportTheArgument_When_AUserOverloadSelectsTheResultConversion()
    {
        // arrange
        const string source = """
            using Foam;
            using static App.SExtensions;

            namespace App;

            public static partial class S
            {
                [Step]
                public sealed partial record Load(int Id)
                {
                    private int Execute() => Id;
                }
            }

            internal static class Handler
            {
                public static int Run() => M(Load(1));
                private static int M(object value) => 1;
                private static int M(Result<int> result) => 2;
            }
            """;
        var test = new CompilationTest(source, withImplementationOutput: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var tree = run.Output.SyntaxTrees.Single(static tree => tree.FilePath == "Steps.cs");
        var model = run.Output.GetSemanticModel(tree);
        var call = tree.GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes()
            .OfType<InvocationExpressionSyntax>()
            .Single(static call => call.Expression.ToString() == "M");
        var method =
            Assert.IsType<IMethodSymbol>(
                model.GetSymbolInfo(call, TestContext.Current.CancellationToken).Symbol,
                exactMatch: false);
        Assert.Equal("Foam.Result<int>", method.Parameters[0].Type.ToDisplayString());
        var diagnostic = Assert.Single(diagnostics, static item => item.Id == "FOAM205");
        Assert.Equal(
            "Load(1)",
            tree.GetText(TestContext.Current.CancellationToken).ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("static System.Func<Result<Project>> Run = () => Load(1);", "Load(1)")]
    [InlineData("static object Run() => Ok(Load(1));", "Ok(Load(1))")]
    [InlineData("static Result<Project>[] Run() => [Load(1)];", "Load(1)")]
    [InlineData("static Result<Project>[] Run(S.Load[] steps) => [.. steps];", ".. steps")]
    [InlineData("static (Result<Project>, int) Run((S.Load, int) pair) => pair;", "pair")]
    [InlineData(
        "static void Run(S.Load[] steps) { foreach (Result<Project> result in steps) { } }",
        "foreach (Result<Project> result in steps) { }")]
    [InlineData(
        "static System.Func<IRunnable<Project, Never>, Result<Project>> Run = Ok<Project, Never>;",
        "Ok<Project, Never>")]
    [InlineData("static S.ObjectInput Run() => ObjectInput(Ok(Load(1)));", "Ok(Load(1))")]
    [InlineData("static S.ResultInput Run() => ResultInput(Load(1));", "Load(1)")]
    [InlineData("static bool Run() => ((Result<Project>)Load(1)) is { };", "(Result<Project>)Load(1)")]
    [InlineData("static int Run() => ((Result<Project>)Load(1)) switch { _ => 0 };", "(Result<Project>)Load(1)")]
    [InlineData("static Result<Project> Run() { Result<Project> Local() => Load(1); return Local(); }", "Load(1)")]
    [InlineData("static string Run() => $\"{(Result<Project>)Load(1)}\";", "(Result<Project>)Load(1)")]
    [InlineData(
        "static Result<Project> Run() => (Result<Project>)default(S.Load)!;",
        "(Result<Project>)default(S.Load)!")]
    public async Task Analyze_Should_ReportUnexecutedStep_When_NoPlanRunsTheConversion(string member, string expected)
    {
        // arrange
        var test = Consumer(
            $$"""
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;

            internal static class Handler
            {
                {{member}}
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(await run.AnalyzeAsync(), static item => item.Id == "FOAM205");
        Assert.Equal(
            expected,
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Load(1)", "FOAM301")]
    [InlineData("Ok(Load(1))", "FOAM205")]
    public async Task Analyze_Should_ReportUnexecutedStep_When_AResultReturningLeafReturnsIt(
        string outcome,
        string diagnosticId)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;

            namespace Example;

            [Step]
            internal sealed partial record Run
            {
                private Result<Project> Execute() => {{outcome}};
            }
            """,
            withImplementationOutput: true);
        test.Add(Library, "Projects.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            static item => item.Severity >= DiagnosticSeverity.Warning);
        var diagnostic = Assert.Single(issues, static item => item.Id is "FOAM205" or "FOAM301");
        Assert.Equal(diagnosticId, diagnostic.Id);
        Assert.Equal(
            "Load(1)",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Load(Id).Map(project => ((Result<Project>)Load(Id)).Value)", "(Result<Project>)Load(Id)")]
    [InlineData("Load(Id).Then(project => ObjectInput(Ok(Load(Id))).Map(_ => project))", "Ok(Load(Id))")]
    [InlineData("Load(Id).Then(project => ResultInput(Load(Id)).Map(_ => project))", "Load(Id)")]
    public async Task Analyze_Should_ReportUnexecutedStep_When_ACompositionUsesItsResultAsData(
        string plan,
        string expected)
    {
        // arrange
        var run = Compile(plan, assembly: null);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(issues, static item => item.Id == "FOAM205");
        Assert.Equal("Steps.cs", diagnostic.Location.SourceTree!.FilePath);
        Assert.Equal(
            expected,
            diagnostic
                .Location.SourceTree.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    [Theory]
    [InlineData("Id > 0 ? Ok(Deny(Id)) : Error(new Missing())")]
    [InlineData("Id switch { 1 => Ok(Deny(Id)), _ => Error(new Missing()) }")]
    [InlineData(
        "(from owner in Load(Id) from changed in Id > 0 ? Ok(Deny(owner.Id)) : Error(new Missing()) select changed)")]
    [InlineData("Forward(Id > 0 ? Ok(Deny(Id)) : Error(new Missing()))")]
    public async Task Generate_Should_KeepBothErrors_When_AComposedBranchWrapsAStep(string branch)
    {
        // arrange
        var run = Compile(branch, assembly: null);

        // act
        var diagnostics = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(diagnostics);
        string[] errors = ["Projects.Denied", "Projects.Missing"];
        var owner = run.Output.GetTypeByMetadataName("App.Run")!;
        var contract = owner
            .GetAttributes()
            .Single(static attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.Equal(
            errors,
            contract.ConstructorArguments[0].Values.Select(static item => item.Value?.ToString()).Order(StringComparer.Ordinal));
        var typedStep = Assert.Single(owner.AllInterfaces, static type => type is { Name: "IStep", Arity: 2 });
        Assert.Equal("Projects.Project", typedStep.TypeArguments[0].ToDisplayString());
        var union = (INamedTypeSymbol)typedStep.TypeArguments[1];
        Assert.Equal(
            errors,
            union
                .GetUnionCaseFactories()
                .SelectMany(static factory => factory.Parameters)
                .Select(static parameter => parameter.Type.ToDisplayString())
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Analyze_Should_ReportTheMissingCase_When_OrElseDoesNotCoverAllWrappedBranchErrors()
    {
        // arrange
        const string plan =
            "(Id > 0 ? Ok(Deny(Id)) : Error(new Missing())).OrElse(e => e switch { Denied => Ok(new Project(Id)) })";
        var run = Compile(plan, assembly: null);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Single(issues, static diagnostic => diagnostic.Id == "FOAM310");
    }

    [Theory]
    [InlineData("graphql")]
    [InlineData("mediator")]
    public async Task Analyze_Should_ReportTheConversion_When_AHandlerReturnsAResult(string integration)
    {
        // arrange
        var host = integration switch
        {
            "graphql" => """
                [HotChocolate.Types.QueryType]
                public static partial class Query
                {
                    public static Result<Project> Product() => Load(1);
                }
                """,
            _ => """
                internal record Query : Mocha.Mediator.IQuery<Result<Project>>;

                internal sealed class Handler : Mocha.Mediator.IQueryHandler<Query, Result<Project>>
                {
                    public ValueTask<Result<Project>> HandleAsync(Query query, CancellationToken cancellationToken)
                        => new(Load(1));
                }
                """
        };
        var test = new CompilationTest(
            $$"""
            using System.Threading;
            using System.Threading.Tasks;
            using Foam;
            using Projects;
            using static Projects.SExtensions;

            namespace Example;

            {{host}}
            """,
            withHotChocolate: integration == "graphql",
            withMocha: integration == "mediator",
            withImplementationOutput: true);
        test.Add(Library, "Projects.cs");

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        run.AssertValid();
        var diagnostic = Assert.Single(await run.AnalyzeAsync(), static item => item.Id == "FOAM205");
        Assert.Equal(
            "Load(1)",
            diagnostic
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(diagnostic.Location.SourceSpan));
    }

    private static CompilationTest Consumer(string source)
    {
        var test = new CompilationTest(source, withImplementationOutput: true);
        test.Add(Library, "Projects.cs");
        return test;
    }

    private static RunResult Compile(string plan, RunResult? assembly)
    {
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;

            namespace App;

            [Step]
            internal sealed partial record Run(int Id)
            {
                private IStep<Project> Execute() => {{plan}};
            }
            """,
            reference: assembly?.EmitReference(),
            withImplementationOutput: true);
        if (assembly is null)
        {
            test.Add(Library, "Projects.cs");
        }

        return test.Run(allowAuthoredErrors: true);
    }
}
