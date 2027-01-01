using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed class BranchTypeTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;
        namespace Projects;

        public sealed record Project(int Id);
        public sealed record Taken;

        public static partial class S
        {
            [Step] public sealed partial record Load(int Id) { private Project Execute() => new(Id); }
            [Step] public sealed partial record Create(int Id) { private Project Execute() => new(Id + 10); }
            [Step] public sealed partial record Find(int Id) { private Project? Execute() => Id == 0 ? null : new(Id); }
            [Step] public sealed partial record Touch(int Id) { private int Execute() => Id; }
            [Step] public sealed partial record Forward(IStep<Project> Child) { private IStep<Project> Execute() => Child; }
            [Step] public sealed partial record Authored(int Id)
            {
                private Project Execute() => new(Id + 20);
                public static implicit operator Result<Project>(Authored step) => Ok(new Project(step.Id + 100));
            }
            [Step] public sealed partial record OtherAuthored(int Id)
            {
                private Project Execute() => new(Id + 30);
                public static implicit operator Result<Project>(OtherAuthored step) => Ok(new Project(step.Id + 200));
            }
        }
        """;

    private const string Shadow = """
        using Foam;
        using Projects;
        namespace Shadow;

        public static partial class S
        {
            [Step] public sealed partial record Ok(Projects.S.Load Source) { private Project Execute() => new(Source.Id + 100); }
        }
        """;

    private static readonly Lazy<RunResult> s_library = new(() =>
        new CompilationTest(Library, "Projects", withImplementationOutput: true).Run()
    );

    private const string CompilerMarker = """
        namespace System.Runtime.CompilerServices;
        internal sealed class CompilerGeneratedAttribute : System.Attribute;
        """;

    private static readonly Lazy<RunResult> s_libraryWithMarker = new(() =>
    {
        var test = new CompilationTest(Library, "Projects", withImplementationOutput: true);
        AddCompilerMarker(test);
        return test.Run();
    });

    private const string ErrorArm = "Error(new Taken())";
    private const string MixedNullable =
        "Load(Id).Then(p => Id == 1 ? Load(p.Id) : Id == 2 ? Find(p.Id) : Error(new Taken()))";

    public static MatrixTheoryData<
        (string Body, string Error, string Fix, string Other, string Expected),
        bool
    > ReportingRows
        => new(
            [
                (
                    "Load(Id).Then(p => Id == 1 ? Load(p.Id) : Error(new Taken()))",
                    "CS0411",
                    "Ok(Load(p.Id))",
                    ErrorArm,
                    "1, Taken"),
                (
                    "from p in Load(Id) from q in Id == 1 ? Load(p.Id) : Create(p.Id) select q",
                    "CS1942",
                    "Ok(Load(p.Id))",
                    "Create(p.Id)",
                    "1, 12"),
                (
                    "from p in Load(Id) select Id switch { 1 => Load(p.Id), 2 => Create(p.Id), _ => Error(new Taken()) }",
                    "CS1942",
                    "Ok(Load(p.Id))",
                    "Create(p.Id)",
                    "1, 12"),
                ("Id == 1 ? Load(Id) : Error(new Taken())", "CS0029", "Ok(Load(Id))", ErrorArm, "1, Taken"),
                (
                    "Load(Id).Then(p => Id == 1 ? Load(p.Id) : Id == 2 ? Create(p.Id) : Error(new Taken()))",
                    "CS0411",
                    "Ok(Load(p.Id))",
                    "Create(p.Id)",
                    "1, 12"),
                (
                    "Load(Id).Then(p => Id == 1 ? (from q in Load(p.Id) select q) : Error(new Taken()))",
                    "CS0411",
                    "Ok(from q in Load(p.Id) select q)",
                    ErrorArm,
                    "1, Taken"),
                (
                    "Load(Id).Then(p => Id == 1 ? Load(p.Id).Map(q => q) : Error(new Taken()))",
                    "CS0411",
                    "Ok(Load(p.Id).Map(q => q))",
                    ErrorArm,
                    "1, Taken"),
                (
                    "Load(Id).Then(p => Id == 1 ? Load(p.Id) : Authored(p.Id))",
                    "CS0411",
                    "Ok(Authored(p.Id))",
                    "Load(p.Id)",
                    "1, 22"),
                (
                    "Load(Id).Then(p => Id == 1 ? Authored(p.Id) : Error(new Taken()))",
                    "CS0411",
                    "Ok(Authored(p.Id))",
                    ErrorArm,
                    "21, Taken"),
                (
                    "Load(Id).Then(p => Id == 1 ? Load(p.Id) : Error(new Taken()))",
                    "CS0411",
                    "global::Foam.Flow.Ok(Load(p.Id))",
                    ErrorArm,
                    "1, Taken")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(ReportingRows))]
    public async Task Run_Should_UseTheSuggestedArm_When_APlanBranchHasNoCommonType(
        (string Body, string Error, string Fix, string Other, string Expected) row,
        bool referenced)
    {
        // arrange
        var shadow = row.Fix.StartsWith("global::", StringComparison.Ordinal);
        var source = MakeSource(row.Body, shadow, nullable: false);
        var run = Compile(source, referenced, shadow);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == row.Error);
        var diagnostic = Assert.Single(issues);
        AssertHint(diagnostic, source, row.Fix, row.Other);
        await AssertRunsAsync(diagnostic, source, referenced, shadow, row.Expected);
    }

    public static MatrixTheoryData<
        (string Body, string[] Fixes, string Expected, string? OtherIssue),
        bool
    > CombinedRows
        => new(
            [
                (
                    "from p in Load(Id) from q in Id == 1 ? Load(1) : Create(2) "
                        + "from r in Id == 1 ? Load(3) : Create(4) select r",
                    ["Ok(Load(1))", "Ok(Load(3))"],
                    "3, 14",
                    null),
                (
                    "Load(Id).Then(p => Id == 1 ? Load(1) : Error(new Taken()))"
                        + ".Then(p => Id == 2 ? Load(p.Id) : Create(p.Id))",
                    ["Ok(Load(1))", "Ok(Load(p.Id))"],
                    "11, Taken",
                    null),
                (
                    "Load(Id).Then(p => Id == 1 ? Load(1) : Authored(2))"
                        + ".Then(p => Id == 1 ? Load(p.Id) : Create(p.Id))",
                    ["Ok(Authored(2))", "Ok(Load(p.Id))"],
                    "1, 32",
                    null),
                (
                    "from p in Load(Id) from q in Id == 1 ? Load(1) : Authored(2) "
                        + "from r in Id == 1 ? Load(q.Id) : Create(q.Id) select r",
                    ["Ok(Authored(2))", "Ok(Load(q.Id))"],
                    "1, 32",
                    null),
                ("Find(Id).Then(p => Id == 1 ? Load(p.Id) : Create(2))", ["Ok(Load(p.Id))"], "1, 12", "CS8602"),
                (
                    "from p in Load(Id) from q in Id == 1 ? Load(p.Id) : Create(p.Id) "
                        + "from r in Id == 1 ? Load(q.Id) : Create(q.Id) "
                        + "select Id == 1 ? Load(r.Id) : Create(r.Id)",
                    ["Ok(Load(p.Id))", "Ok(Load(q.Id))", "Ok(Load(r.Id))"],
                    "1, 32",
                    null),
                (
                    "Id < 3 ? Load(Id).Then(p => Id == 1 ? Load(p.Id) : Error(new Taken())) : Error(new Taken())",
                    ["Ok(Load(Id).Then(p => Id == 1 ? Load(p.Id) : Error(new Taken())))", "Ok(Load(p.Id))"],
                    "1, Taken",
                    null),
                (
                    "Find(Id).Map(p => p.Id).Then(_ => Id == 1 ? Load(1) : Error(new Taken()))",
                    ["Ok(Load(1))"],
                    "1, Taken",
                    "CS8602"),
                (
                    "Load(Id).Then(_ => Id == 1 ? Load(1) : Error(new Taken()))" + ".Map(p => new Project(p.Missing))",
                    ["Ok(Load(1))"],
                    "1, Taken",
                    "CS1061")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(CombinedRows))]
    public async Task Run_Should_UseTheSuggestedArms_When_OtherSitesHaveCompilerIssues(
        (string Body, string[] Fixes, string Expected, string? OtherIssue) row,
        bool referenced)
    {
        // arrange
        var source = MakeSource(row.Body, shadow: false, nullable: false);
        var run = Compile(source, referenced, shadow: false);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(row.Fixes, issues.Select(diagnostic => diagnostic.Properties.GetValueOrDefault("foam.fix")));
        Assert.All(issues, issue => Assert.Equal("FOAM230", issue.Id));
        var editedSource = ApplyHints(source, issues);
        if (row.OtherIssue == "CS1061")
        {
            AssertCompilerIssues(Compile(editedSource, referenced, shadow: false), "CS1061");
            editedSource = editedSource.Replace("p.Missing", "p.Id", StringComparison.Ordinal);
        }
        var fixedRun = Compile(editedSource, referenced, shadow: false);
        AssertCompilerIssues(fixedRun, row.OtherIssue == "CS8602" ? ["CS8602"] : []);
        Assert.Empty(await fixedRun.AnalyzeAsync());
        fixedRun.AssertNoResultUseInPlan();
        Assert.Equal([row.Expected, row.Expected], await ExecuteAsync(fixedRun, referenced));
    }

    public static MatrixTheoryData<bool, bool> AuthoredConversionRows => new([false, true], [false, true]);

    [Theory]
    [MemberData(nameof(AuthoredConversionRows))]
    public async Task Analyze_Should_SkipTheBranch_When_BothArmsHaveAuthoredConversions(bool query, bool referenced)
    {
        // arrange
        const string branch = "Id == 1 ? Authored(1) : OtherAuthored(2)";
        const string next = "Id == 1 ? Load(3) : Create(4)";
        var body = query
            ? $"from p in Load(Id) from q in {branch} from r in {next} select r"
            : $"Load(Id).Then(p => {branch}).Then(p => {next})";
        var run = Compile(MakeSource(body, shadow: false, nullable: false), referenced, shadow: false);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(
            query ? ["Ok(Load(3))"] : Array.Empty<string>(),
            issues.Select(issue => issue.Properties.GetValueOrDefault("foam.fix")));
    }

    private static void AssertCompilerIssues(RunResult run, params string[] expected)
        => Assert.Equal(
            expected,
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
                .Select(diagnostic => diagnostic.Id)
                .Distinct());

    private static string ApplyHints(string source, Diagnostic[] issues)
    {
        var edits = new List<TextChange>();
        foreach (var issue in issues)
        {
            var span = issue.Location.SourceSpan;
            var fix = (InvocationExpressionSyntax)SyntaxFactory.ParseExpression(issue.Properties["foam.fix"]!);
            var operand = fix.ArgumentList.Arguments[0].Expression.Span;
            edits.Add(new(new TextSpan(span.Start, 0), fix.ToString()[..operand.Start]));
            edits.Add(new(new TextSpan(span.End, 0), fix.ToString()[operand.End..]));
        }
        return SourceText.From(source).WithChanges(edits.OrderBy(edit => edit.Span.Start)).ToString();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_PreserveTheNullableValue_When_TheStepAndErrorNeedACommonType(bool referenced)
    {
        // arrange
        var source = MakeSource("Id == 1 ? Find(0) : Error(new Taken())", shadow: false, nullable: true);
        var run = Compile(source, referenced, shadow: false);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Contains(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Id == "CS0029");
        var diagnostic = Assert.Single(issues);
        AssertHint(diagnostic, source, "Ok(Find(0))", ErrorArm);
        await AssertRunsAsync(diagnostic, source, referenced, shadow: false, "null, Taken");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_NotSuggestOk_When_BothPossibleEditsLeaveAMixedNullabilityWarning(bool referenced)
    {
        // arrange
        var source = MakeSource(MixedNullable, shadow: false, nullable: true);
        var run = Compile(source, referenced, shadow: false);
        var token = TestContext.Current.CancellationToken;

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Contains(run.Output.GetDiagnostics(token), issue => issue.Id == "CS0411");
        Assert.Empty(issues);
        foreach (var arm in new[] { "Load(p.Id)", "Find(p.Id)" })
        {
            var edited = Compile(
                source.Replace(arm, $"Ok({arm})", StringComparison.Ordinal),
                referenced,
                shadow: false);
            Assert.Contains(edited.Output.GetDiagnostics(token), issue => issue.Id == "CS8619");
        }
    }

    private static void AssertHint(Diagnostic diagnostic, string source, string fix, string other)
    {
        var call = (InvocationExpressionSyntax)SyntaxFactory.ParseExpression(fix);
        var arm = call.ArgumentList.Arguments[0].Expression.ToString();
        var span = diagnostic.Location.SourceSpan;
        Assert.Equal(
            ("FOAM230", DiagnosticSeverity.Error, "Steps.cs", arm, fix),
            (
                diagnostic.Id,
                diagnostic.Severity,
                diagnostic.Location.SourceTree!.FilePath,
                source.Substring(span.Start, span.Length),
                diagnostic.Properties["foam.fix"]));
        Assert.Equal(
            $"C# finds no common type for '{arm}' and '{other}' in 'App.Case'. Wrap the step in Ok: '{fix}'. "
                + "See https://chillicream.com/docs/foam/diagnostics/foam230 or docs/diagnostics/foam230.md in the Foam package.",
            diagnostic.GetMessage());
    }

    private static async Task AssertRunsAsync(
        Diagnostic diagnostic,
        string source,
        bool referenced,
        bool shadow,
        string expected)
    {
        var fixedSource = SourceText
            .From(source)
            .WithChanges(new TextChange(diagnostic.Location.SourceSpan, diagnostic.Properties["foam.fix"]!));
        var fixedRun = Compile(fixedSource.ToString(), referenced, shadow);
        fixedRun.AssertValid();
        Assert.Empty(await fixedRun.AnalyzeAsync());
        fixedRun.AssertNoResultUseInPlan();
        Assert.Equal([expected, expected], await ExecuteAsync(fixedRun, referenced));
    }

    [Theory]
    [InlineData("Id == 1 ? Load(Id) : Create(Id)")]
    [InlineData("Load(Id).Then(_ => Id == 1 ? Load(1) : Load(2))")]
    [InlineData("Load(Id).Then(_ => Id == 1 ? Load(1) : Ok(new Project(2)))")]
    [InlineData("Load(Id).Then(_ => Id == 1 ? Ok(Load(1)) : Create(2))")]
    [InlineData("Load(Id).Then(_ => Id == 1 ? Load(1) : Touch(2))")]
    [InlineData("Load(Id).Then(_ => Id == 1 ? Authored(1) : OtherAuthored(2))")]
    [InlineData("Load(Id).Map(p => Describe(Id switch { 1 => Load(1), _ => Error(new Taken()) }))")]
    [InlineData("from p in Load(Id) let r = Id == 1 ? Load(1) : Error(new Taken()) select p")]
    [InlineData("{ var data = Id == 1 ? Load(1) : Error(new Taken()); return Load(Id); }")]
    [InlineData("Make(Id == 1 ? Load(1) : Error(new Taken()))")]
    [InlineData("Make(from p in Load(Id) select Id switch { 1 => Load(1), _ => Error(new Taken()) })")]
    [InlineData("Make(() => Id == 1 ? Load(1) : Error(new Taken()))")]
    public async Task Analyze_Should_NotSuggestOk_When_TheBranchDoesNotNeedARunnableResult(string body)
    {
        // arrange
        var run = Compile(MakeSource(body, shadow: false, nullable: false), referenced: false, shadow: false);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.DoesNotContain(issues, static diagnostic => diagnostic.Id == "FOAM230");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_NotSuggestOk_When_TheGeneratorRejectedAnOpaqueArm(bool referenced)
    {
        // arrange
        const string body = "Load(Id).Then(_ => Id == 1 ? Opaque(Id) : Error(new Taken()))";
        var run = Compile(MakeSource(body, shadow: false, nullable: false), referenced, shadow: false);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetTypeByMetadataName("App.Case")!.GetMembers("__FoamSharedPlan"));
        Assert.DoesNotContain(issues, static diagnostic => diagnostic.Id == "FOAM230");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Run_Should_UseTheStep_When_TheConversionHasALocalCompilerGeneratedAttribute(bool referenced)
    {
        // arrange
        var source = MakeSource("Load(Id).Then(p => Id == 1 ? Load(5) : Ok(p))", shadow: false, nullable: false);
        var run = Compile(source, referenced, shadow: false, compilerMarker: true);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        Assert.Empty(issues);
        run.AssertNoResultUseInPlan();
        Assert.Equal(["5, 2", "5, 2"], await ExecuteAsync(run, referenced, compilerMarker: true));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_RejectData_When_TheConversionHasALocalCompilerGeneratedAttribute(bool referenced)
    {
        // arrange
        var source = MakeSource("Load(Use(new Projects.S.Load(1)))", shadow: false, nullable: false);
        var run = Compile(source, referenced, shadow: false, compilerMarker: true);

        // act
        var issues = await run.AnalyzeAsync();

        // assert
        run.AssertValid();
        var issue = Assert.Single(issues);
        Assert.Equal("FOAM205", issue.Id);
        Assert.Equal(
            "new Projects.S.Load(1)",
            issue
                .Location.SourceTree!.GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
    }

    private static string MakeSource(string body, bool shadow, bool nullable)
    {
        var execute = body.StartsWith('{') ? body : $"=> {body};";
        var suffix = nullable ? "?" : "";
        return $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Testing;
            using Projects;
            using static Foam.Flow;
            using static Projects.SExtensions;
            {{(shadow ? "using static Shadow.SExtensions;" : "")}}
            namespace App;

            [Step] public sealed partial record Case(int Id)
            {
                private IStep<Project{{suffix}}> Execute() {{execute}}
                private static int Use(Result<Project> result) => 1;
                private static Project Describe(object value) => new(9);
                private static IStep<Project> Make<T>(T value) => Load(9);
                internal static IStep<Project> Opaque(int id) => Load(id);

                public static async Task<string[]> Probe()
                {
                    var compiled = new List<string>();
                    var walked = new List<string>();
                    foreach (var id in new[] { 1, 2 })
                    {
                        var step = new Case(id);
                        compiled.Add(Observe(await StepRuntime.Default.RunAsync(Plan, step, default)));
                        walked.Add(Observe(await StepRuntime.Default.RunAsync(Plan.WithoutCompiledMethods(), step, default)));
                    }
                    return [string.Join(", ", compiled), string.Join(", ", walked)];

                    static string Observe(Result<Project{{suffix}}> result)
                        => result.IsOk ? result.Value?.Id.ToString() ?? "null" : result.Error.Value.GetType().Name;
                }
            }
            """;
    }

    private static RunResult Compile(string source, bool referenced, bool shadow, bool compilerMarker = false)
    {
        var library = compilerMarker ? s_libraryWithMarker : s_library;
        var test = new CompilationTest(
            source,
            reference: referenced ? library.Value.EmitReference() : null,
            withImplementationOutput: true,
            withTesting: true);
        if (!referenced)
        {
            test.Add(Library, "Projects.cs");
            if (compilerMarker)
            {
                AddCompilerMarker(test);
            }
        }
        if (shadow)
        {
            test.Add(Shadow, "Shadow.cs");
        }
        return test.Run(allowAuthoredErrors: true);
    }

    private static void AddCompilerMarker(CompilationTest test)
    {
        test.Add(CompilerMarker, "CompilerMarker.cs");
        var options = test.Compilation.Options;
        test.SetOptions(
            options.WithSpecificDiagnosticOptions(
                options.SpecificDiagnosticOptions.SetItem("CS0436", ReportDiagnostic.Suppress)));
    }

    private static async Task<string[]> ExecuteAsync(RunResult run, bool referenced, bool compilerMarker = false)
    {
        var context = new AssemblyLoadContext(nameof(BranchTypeTests), isCollectible: true);
        try
        {
            if (referenced)
            {
                Load((compilerMarker ? s_libraryWithMarker : s_library).Value);
            }
            var method = Load(run).GetType("App.Case", throwOnError: true)!.GetMethod("Probe")!;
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
