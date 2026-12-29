using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class RunnableOkTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Projects;

        public sealed record Project(int Id);
        public sealed record Denied;
        public sealed record Missing;
        public sealed class Writable;
        public sealed class Handle : System.IDisposable { public void Dispose() { } }

        [Step] public sealed partial record Load(int Id) { private Project Execute() => new(Id); }
        [Step] public sealed partial record Deny(int Id) { private Result<Project> Execute() => Error(new Denied()); }
        [Step] public sealed partial record TryLoad(int Id)
        {
            private Result<Project> Execute() => Id > 0 ? Ok(new Project(Id)) : Error(new Missing());
        }
        [Step] public sealed partial record Open { private Handle Execute() => new(); }
        [Step] public sealed partial record Forward(IStep<Project> Next) { private IStep<Project> Execute() => Next; }
        [Step] public sealed partial record CanWrite([Ensures<Writable>] Project Project)
        {
            private static bool Check([Proves<Writable>] Project project) => project.Id > 0;
            private IStep<Unit> Execute() => Check(Project) ? Ok() : Error(new Denied());
        }
        [Step] public sealed partial record Write([Requires<Writable>] Project Project)
        {
            private Project Execute() => new(Project.Id + 100);
        }
        """;

    private static readonly Lazy<RunResult> s_library = new(() =>
        new CompilationTest(Library, "Projects", withImplementationOutput: true).Run()
    );

    public static MatrixTheoryData<(string Body, string Expected), bool> Wrappers
        => new(
            [
                ("Forward(Ok(Load(Id)))", "1"),
                ("Load(Id).Do(p => CanWrite(p)).Then(p => Forward(Ok(Write(p))))", "101"),
                ("Forward(Ok(Deny(1)))", "Denied"),
                ("new Forward(Ok(Load(1)))", "1"),
                ("Ok(Load(1)).Forward()", "1"),
                ("Forward(Id == 1 ? Ok(Load(1)) : Ok(new Project(2)))", "1"),
                ("Forward(Id switch { 1 => Ok(Load(1)), _ => Error(new Missing()) })", "1"),
                ("Forward(Ok(Load(1)).Then(p => Ok(p)))", "1"),
                ("Forward(Forward(Ok(Load(1))))", "1"),
                ("Forward(next: Ok(Load(1)))", "1"),
                ("Forward(Ok(Id == 1 ? Load(1) : Load(2)))", "1"),
                ("Forward(Ok((IStep<Project>)Load(1)))", "1"),
                ("Forward((Ok(Load(1))))", "1"),
                ("Forward((IStep<Project>)Ok(Load(1)))", "1"),
                ("Forward((Ok(Load(1)))!)", "1"),
                ("Forward(from x in Ok(Load(1)) select x)", "1"),
                ("Forward(Choice<Project>(Ok(Load(1))))", "1"),
                ("Forward(Ok(new Project(4)))", "4"),
                ("from p in Load(Id) from q in Forward(Ok(Load(p.Id))) select q", "1"),
                ("WhenAll(Forward(Ok(Load(1))), Load(2)).Map((a, b) => a)", "1"),
                ("Forward(Ok(Load(1).Then(p => Load(p.Id + 1))))", "2"),
                ("Forward(Ok(Forward(Load(1))))", "1"),
                ("Forward(Id == 1 ? Load(1) : Ok(new Project(2)))", "1"),
                ("Forward(Ok(Load(Id + 5)))", "6"),
                (
                    "Forward(Ok(Deny(1))).OrElse(e => e switch { Denied => Ok(new Project(9)), _ => Error(new Missing()) })",
                    "9"),
                ("Ok(Load(1)).Timeout(TimeSpan.FromSeconds(9))", "1"),
                ("Foam.Resilience.Steps.Timeout(Ok(Load(1)), TimeSpan.FromSeconds(9))", "1")
            ],
            [false, true]);

    public static MatrixTheoryData<string, bool> OkOperands
        => new(
            [
                "Id == 1 ? Ok(Using(Open(), h => Load(1))) : Error(new Missing())",
                "Ok(WhenAll(Load(1), Load(2)).Map((a, b) => a))",
                "Ok(Validate(Load(1), TryLoad(2)).Map((a, b) => a))",
                "Ok(Provide(Load(1), \"x\"))",
                "Ok(ForEach(new[] { 1 }, x => Load(x)).Map(items => items[0]))",
                "Ok(Load(1).Forward())",
                "Ok(Load(1)!)",
                "Ok(Ok(Load(1)))",
                "Ok<Project, Never>(Load(1))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(Wrappers))]
    public async Task Run_Should_PassTheRunnableChild_When_AWrapperReceivesOk(
        (string Body, string Expected) row,
        bool referenced)
    {
        // arrange
        var run = Compile(row.Body, referenced);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        run.AssertNoResultUseInPlan();
        Assert.Equal([row.Expected, row.Expected], await ExecuteAsync(run, referenced));
    }

    [Theory]
    [MemberData(nameof(OkOperands))]
    public async Task Run_Should_UseTheBoundOverload_When_OkTakesAComposition(string body, bool referenced)
    {
        // arrange
        var run = Compile(body, referenced);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        run.AssertNoResultUseInPlan();
        Assert.Equal(["1", "1"], await ExecuteAsync(run, referenced));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task Analyze_Should_ReportTheAuthoredCall_When_APlanCopyUsesAnUnexecutedStep(bool mapped, bool convert)
    {
        // arrange
        var run = Compile("Forward(Ok(Load(Id)))", referenced: true);
        var token = TestContext.Current.CancellationToken;
        var owner = run.Output.GetTypeByMetadataName("App.Case")!;
        var plan = owner.GetMembers("__FoamSharedPlan").Single().DeclaringSyntaxReferences.Single().SyntaxTree;
        var root = plan.GetRoot(token);
        var helper = root.DescendantNodes()
            .OfType<MethodDeclarationSyntax>()
            .Single(static method =>
                method.Identifier.ValueText.StartsWith("Execute_Call_Forward", StringComparison.Ordinal)
            );
        var call = helper.DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
        var child = call.ArgumentList.Arguments[0].Expression;
        var copy = SyntaxFactory
            .ParseExpression(
                convert
                    ? "(global::Foam.Result<global::Projects.Project>)new global::Projects.Load(1)"
                    : $"global::Foam.Flow.Ok({child})")
            .WithTriviaFrom(child);
        if (!mapped)
        {
            copy = copy.WithLeadingTrivia(
                copy.GetLeadingTrivia().AddRange(SyntaxFactory.ParseLeadingTrivia("\n#line default\n")));
        }
        var copyMark = new SyntaxAnnotation();
        var rewritten = plan.WithRootAndOptions(
            root.ReplaceNode(child, copy.WithAdditionalAnnotations(copyMark)),
            plan.Options);
        var changed = rewritten.GetRoot(token).GetAnnotatedNodes(copyMark).Single();
        var stale = run with { Output = run.Output.ReplaceSyntaxTree(plan, rewritten) };

        // act
        var issues = await stale.AnalyzeAsync();

        // assert
        stale.AssertValid();
        Assert.Equal(mapped, changed.GetLocation().GetMappedLineSpan().HasMappedPath);
        var issue = Assert.Single(issues, static issue => issue.Id == "FOAM205");
        Assert.Equal("Steps.cs", issue.Location.SourceTree!.FilePath);
        Assert.Equal("Ok(Load(Id))", issue.Location.SourceTree.GetText(token).ToString(issue.Location.SourceSpan));
    }

    [Fact]
    public async Task Run_Should_KeepBothArmsRunnable_When_TheAuthoredCastPreventsConversion()
    {
        // arrange
        var run = Compile(
            "Load(Id)",
            referenced: true,
            """
            public static async Task<string[]> ProbeCast()
            {
                static IStep<Project> Pick(int id) => id > 0 ? (IStep<Project>)Load(1) : Ok(new Project(2));
                var first = await StepRuntime.Default.ExecuteAsync(Pick(1), default);
                var second = await StepRuntime.Default.ExecuteAsync(Pick(0), default);
                return [first.Value.Id.ToString(), second.Value.Id.ToString()];
            }
            """);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        Assert.Equal(["1", "2"], await ExecuteAsync(run, referenced: true, "ProbeCast"));
    }

    private static RunResult Compile(string body, bool referenced, string additionalMembers = "")
    {
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Resilience;
            using Foam.Testing;
            using Projects;
            using static Foam.Flow;
            using static Projects.Steps;
            namespace App;

            [Step] public sealed partial record Case(int Id)
            {
                private IStep<Project> Execute() => {{body}};

                {{additionalMembers}}

                public static async Task<string[]> Probe()
                {
                    var step = new Case(1);
                    var compiled = await StepRuntime.Default.RunAsync(Plan, step, default);
                    var walked = await StepRuntime.Default.RunAsync(Plan.WithoutCompiledMethods(), step, default);
                    return [Observe(compiled), Observe(walked)];

                    static string Observe(Result<Project> result)
                        => result.IsOk ? result.Value.Id.ToString() : result.Error.Value.GetType().Name;
                }
            }
            """,
            reference: referenced ? s_library.Value.EmitReference() : null,
            withImplementationOutput: true,
            withResilience: true,
            withTesting: true);
        if (!referenced)
        {
            test.Add(Library, "Projects.cs");
        }
        return test.Run(allowAuthoredErrors: true);
    }

    private static async Task<string[]> ExecuteAsync(RunResult run, bool referenced, string entry = "Probe")
    {
        var context = new AssemblyLoadContext(nameof(RunnableOkTests), isCollectible: true);
        try
        {
            if (referenced)
            {
                Load(s_library.Value);
            }
            var method = Load(run).GetType("App.Case", throwOnError: true)!.GetMethod(entry)!;
            return await (Task<string[]>)method.Invoke(null, null)!;
        }
        finally
        {
            context.Unload();
        }

        Assembly Load(RunResult source)
        {
            using var image = new MemoryStream();
            var result = source.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
            image.Position = 0;
            return context.LoadFromStream(image);
        }
    }
}
