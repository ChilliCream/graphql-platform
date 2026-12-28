using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed partial class ChoiceTests
{
    private const string Library = """
        using Foam;
        using static Foam.Flow;

        namespace Projects;

        public sealed record Project(int Id, string Name)
        {
            public bool Checked { get; set; }
        }

        public sealed record Missing(int Id);
        public sealed record Rejected(int Id);
        public sealed record Denied(int Id);
        public sealed record NameTaken(string Name);
        public sealed class Writable;

        public static class ProjectRules
        {
            public static bool IsWritable([Proves<Writable>] this Project project) => project.Id == 1;
        }

        [Step] public readonly partial record struct Load(int Id)
        {
            private Result<Project> Execute() => Id == 3 ? Error(new Missing(Id)) : Ok(new Project(Id, "Draft"));
        }

        [Step] public readonly partial record struct Find(int Id)
        {
            private Project? Execute() => Id == 3 ? null : new Project(Id, "Draft");
        }

        [Step] public readonly partial record struct Reject(int Id)
        {
            private Result<Project> Execute() => Error(new Rejected(Id));
        }

        [Step] public sealed partial record CanWrite([Ensures<Writable>] Project Project)
        {
            private static bool CheckWritable([Proves<Writable>] Project project)
            {
                if (!project.IsWritable())
                {
                    return false;
                }

                project.Checked = true;
                return true;
            }

            private IStep<Unit> Execute() => CheckWritable(Project) ? Ok() : Error(new Denied(Project.Id));
        }

        [Step] public readonly partial record struct Ask([Proves<Writable>(When = true)] Project Project)
        {
            private bool Execute() => Project.IsWritable();
        }

        [Step] public readonly partial record struct Rename([Requires<Writable>] Project Project, string Name)
        {
            private Result<Project> Execute()
                => !Project.IsWritable() ? throw new System.InvalidOperationException()
                    : Name == "Taken" ? Error(new NameTaken(Name)) : Ok(Project with { Name = Name });
        }

        [Step] public readonly partial record struct Open
        {
            private System.IO.MemoryStream Execute() => new(1);
        }

        [Step] public sealed partial record Keep<T>(IStep<T> Next)
        {
            private IStep<T> Execute() => Next;
        }

        """;

    private const string CheckedQuery = "from project in Load(Id) where CanWrite(project) ";
    private const string UncheckedQuery = "from project in Load(Id) ";
    private const string AnswerQuery = UncheckedQuery + "from allowed in Ask(project) ";
    private const string Choice = "CHOICE<Project>(Flag ? Rename(project, Name) : Ok(project))";
    private const string SelectChoice = "from result in " + Choice + " select result";
    private const string RootChoice = "CHOICE<Project>(Flag ? Load(Id) : Reject(Id))";

    [Fact]
    public void Choice_Should_ReturnTheSameStep_When_TheChoiceIsNotNull()
    {
        // arrange
        IStep<int> choice = Flow.Ok(1);

        // act and assert
        Assert.Same(choice, Flow.Choice(choice));
    }

    [Fact]
    public void Choice_Should_RejectNull_When_TheChoiceIsMissing()
        => Assert.Throws<ArgumentNullException>("choice", () => Flow.Choice<int>(null!));

    public static TheoryData<string, string, string, string> EquivalentPlans
        => new()
        {
            { "conditional in query", CheckedQuery + SelectChoice, "", "Launch" },
            {
                "switch in query",
                CheckedQuery
                    + "from result in CHOICE<Project>(Id switch { 1 => Rename(project, Name), _ => Ok(project) }) "
                    + "select result",
                "",
                "Launch"
            },
            {
                "conditional in Then",
                "Load(Id).Do(project => CanWrite(project)).Then(project => " + Choice + ")",
                "",
                "Launch"
            },
            {
                "switch in Then",
                "Load(Id).Do(project => CanWrite(project)).Then(p => CHOICE<Project>(Id switch { 1 => Rename(p, Name), _ => Ok(p) }))",
                "",
                "Launch"
            },
            { "conditional body", RootChoice, "", "Draft" },
            { "switch body", "CHOICE<Project>(Flag switch { true => Load(Id), _ => Reject(Id) })", "", "Draft" },
            {
                "nested arm",
                CheckedQuery
                    + "from result in CHOICE<Project>(Flag ? "
                    + "CHOICE<Project>(Id switch { 1 => Rename(project, Name), _ => Ok(project) }) : Reject(Id)) "
                    + "select result",
                "",
                "Launch"
            },
            {
                "conditional pattern variable",
                CheckedQuery
                    + "from result in CHOICE<Project>(project is { Name: var text } p && Flag "
                    + "? Rename(p, text + Name) : Ok(project)) select result",
                "",
                "DraftLaunch"
            },
            {
                "switch pattern and when",
                CheckedQuery
                    + "from result in CHOICE<Project>(project switch "
                    + "{ { Name: var text } p when Flag => Rename(p, text + Name), _ => Reject(Id) }) select result",
                "",
                "DraftLaunch"
            },
            {
                "nullable value",
                "from found in Find(Id) from result in CHOICE<Project>(found switch { null => Reject(Id), var p => Ok(p) }) "
                    + "select result",
                "",
                "Draft"
            },
            {
                "ForEach body",
                "ForEach(new[] { Id }, id => CHOICE<Project>(Flag ? Load(id) : Reject(id))).Map(all => all[0])",
                "",
                "Draft"
            },
            { "WhenAll child", "WhenAll(" + RootChoice + ", Load(Id)).Map((first, _) => first)", "", "Draft" },
            { "Using body", "Using(Open(), stream => " + RootChoice + ")", "", "Draft" },
            {
                "wrapper body",
                "Pick<Project>(Load(Id), Flag)",
                """
                    [Step] public sealed partial record Pick<T>(IStep<T> Next, bool Flag)
                    {
                        private IStep<T> Execute() => CHOICE<T>(Flag ? Next : Next);
                    }
                    """,
                "Draft"
            },
            {
                "non-branch",
                CheckedQuery + "from result in CHOICE<Project>(Rename(project, Name)) select result",
                "",
                "Launch"
            },
            { "suppressed", CheckedQuery + "from result in " + Choice + "! select result", "", "Launch" }
        };

    [Theory]
    [MemberData(nameof(EquivalentPlans))]
    public async Task Generate_Should_MatchTheCast_When_TheSameChoiceIsComposed(
        string site,
        string plan,
        string extra,
        string expected)
    {
        foreach (var imported in new[] { false, true })
        {
            // arrange
            var library = ReadLibrary(imported);
            var source = Source(plan, extra: extra);

            // act
            var cast = Compile(Expand(source, cast: true), library).Run();
            var choice = Compile(Expand(source, cast: false), library).Run(allowAuthoredErrors: true);

            // assert
            cast.AssertValid();
            choice.AssertValid();
            Assert.Equal(Generated(cast, site), Generated(choice, site));
            Assert.Equal(expected, (await ExecuteAsync(choice, library)).Outcome);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PreserveWrapperCalls_When_ChoiceSuppliesTheChild(bool imported)
    {
        // arrange
        const string probe = """
            public static class WrapperProbe
            {
                public static async Task<(bool Compiled, string Result, string[] Calls)[]> Execute()
                {
                    var results = new System.Collections.Generic.List<(bool, string, string[])>();
                    foreach (var plan in new[] { Run.Plan, Run.Plan.RewriteWithoutCompiledMethods() })
                    {
                        foreach (var (id, flag) in new[] { (1, true), (3, true), (2, false) })
                        {
                            var log = new Foam.Testing.CallLog();
                            var result = await new StepRuntime(log).RunAsync(plan, new Run(id, flag, "Launch"), default);
                            var value = result.IsOk ? (object)result.Value : result.Error.Value;
                            var calls = System.Linq.Enumerable.Select(log.Calls, call => call switch
                            {
                                Load load => $"Load({load.Id})",
                                Reject reject => $"Reject({reject.Id})",
                                Keep<Project> => "Keep<Project>",
                                _ => call.GetType().Name
                            });
                            results.Add((plan.Root.HasCompiledMethod, value.ToString()!, [.. calls]));
                        }
                    }
                    return [.. results];
                }
            }
            """;
        var library = ReadLibrary(imported);
        var source = Source("Keep<Project>(" + RootChoice + ")", extra: probe);

        // act
        var cast = Compile(Expand(source, cast: true), library, withTesting: true).Run();
        var choice = Compile(Expand(source, cast: false), library, withTesting: true).Run();

        // assert
        await AssertValidAsync(cast);
        await AssertValidAsync(choice);
        AssertWrapperSourceParity(cast, choice);
        Assert.Equal(["Projects.Missing", "Projects.Rejected"], ContractErrors(cast));
        Assert.Equal(ContractErrors(cast), ContractErrors(choice));
        await AssertWrapperExecutionParity(cast, choice, library);
    }

    private static void AssertWrapperSourceParity(RunResult cast, RunResult choice)
    {
        const string site = "wrapper child";
        const string planFile = "Foam.PlanNodes.App.Run.0";
        var call = WrapperChildChoiceCall();
        var text = choice.GetSource(planFile);
        var normalized = call.Replace(text, "((IStep<Project>)($1))");

        // The two branches each keep their authored spelling in the wrapper's factory call.
        Assert.Equal(2, call.Matches(text).Count);
        Assert.Equal(
            Generated(cast, site),
            Generated(choice, site)
                .Select(file => file.Name == $"{site}: {planFile}.g.cs" ? (file.Name, normalized) : file));
    }

    [GeneratedRegex(@"(?<=Keep<Project>\()Choice<Project>  \((__child2?_+)\) (?=\);)")]
    private static partial Regex WrapperChildChoiceCall();

    private static async Task AssertWrapperExecutionParity(RunResult cast, RunResult choice, RunResult? library)
    {
        var castRuns = await InvokeAsync<(bool Compiled, string Result, string[] Calls)[]>(
            cast,
            library,
            "App.WrapperProbe",
            []);
        var choiceRuns = await InvokeAsync<(bool Compiled, string Result, string[] Calls)[]>(
            choice,
            library,
            "App.WrapperProbe",
            []);

        Assert.Equal([true, true, true, false, false, false], choiceRuns.Select(static run => run.Compiled));
        Assert.Equal(
            castRuns.Select(static run => (run.Compiled, run.Result)),
            choiceRuns.Select(static run => (run.Compiled, run.Result)));
        Assert.Equal(
            choiceRuns.Take(3).Select(static run => run.Result),
            choiceRuns.Skip(3).Select(static run => run.Result));
        Assert.Equal(
            ["Load(1)", "Load(3)", "Reject(2)"],
            choiceRuns.Take(3).Select(static run => Assert.Single(run.Calls, static call => call != "Keep<Project>")));
        Assert.All(castRuns.Zip(choiceRuns), static pair => Assert.Equal(pair.First.Calls, pair.Second.Calls));
    }

    private static IEnumerable<(string Name, string Text)> Generated(RunResult run, string site)
        => run
            .Result.GeneratedSources.OrderBy(static file => file.HintName, StringComparer.Ordinal)
            .Select(file => ($"{site}: {file.HintName}", file.SourceText.ToString()));

    public static MatrixTheoryData<(string Plan, string Expected), bool> RejectedPlans
        => new(
            [
                (UncheckedQuery + SelectChoice, "FOAM401"),
                (
                    UncheckedQuery
                        + "from result in CHOICE<Project>(Id switch "
                        + "{ 1 => CanWrite(project).Then(_ => Rename(project, Name)), _ => Rename(project, Name) }) "
                        + "select result",
                    "FOAM401"),
                (
                    AnswerQuery
                        + "from result in CHOICE<Project>(allowed || Flag ? Rename(project, Name) : Ok(project)) "
                        + "select result",
                    "FOAM401"),
                (
                    AnswerQuery
                        + "from result in CHOICE<Project>(allowed ? Ok(project) : Rename(project, Name)) "
                        + "select result",
                    "FOAM401"),
                (
                    UncheckedQuery
                        + "from check in CHOICE<Unit>(Flag ? CanWrite(project) : Ok()) "
                        + "from result in Rename(project, Name) select result",
                    "FOAM401"),
                (
                    UncheckedQuery
                        + "from result in CHOICE<Project>(Flag ? CanWrite(project).Map(_ => project) : Ok(project)) "
                        + "select result",
                    "FOAM402"),
                (RootChoice + ".OrElse(e => e switch { Missing => Ok(new Project(Id, Name)) })", "FOAM310"),
                (UncheckedQuery + "from result in " + Choice + "! select result", "FOAM401"),
                (
                    UncheckedQuery
                        + "from result in CHOICE<Project>(Flag ? "
                        + Choice
                        + " : Ok(project)) select result",
                    "FOAM401"),
                (UncheckedQuery + "from result in CHOICE<Project>(Rename(project, Name)) select result", "FOAM401"),
                ("Load(Id).Then(project => Keep<Project>(" + Choice + "))", "FOAM401")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(RejectedPlans))]
    public async Task Generate_Should_ReportTheExistingDiagnostic_When_TheChoiceFailsAPlanRule(
        (string Plan, string Expected) row,
        bool imported)
    {
        // arrange
        var (plan, id) = row;
        var library = ReadLibrary(imported);
        var annotation = id == "FOAM402" ? "[return: Ensures<Writable>]" : "";

        // act
        var run = Compile(Expand(Source(plan, annotation), cast: false), library).Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal((id, DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.Empty(Errors(run));
    }

    public static MatrixTheoryData<(string Plan, string Expected), bool> AcceptedPlans
        => new(
            [
                (
                    AnswerQuery
                        + "from result in CHOICE<Project>(allowed ? Rename(project, Name) : Ok(project)) select result",
                    "Draft"),
                (
                    AnswerQuery
                        + "from result in CHOICE<Project>(allowed && Flag ? Rename(project, Name) : Ok(project)) "
                        + "select result",
                    "Draft"),
                (
                    UncheckedQuery
                        + "from result in CHOICE<Project>(Flag && project.IsWritable() "
                        + "? Rename(project, Name) : Ok(project)) select result",
                    "Draft"),
                (
                    UncheckedQuery
                        + "from check in CHOICE<Unit>(Flag ? CanWrite(project) : CanWrite(project).Then(_ => Ok())) "
                        + "from result in Rename(project, Name) select result",
                    "Denied")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(AcceptedPlans))]
    public async Task Generate_Should_Run_When_BothPathsHonorThePlan((string Plan, string Expected) row, bool imported)
    {
        // arrange
        var (plan, otherOutcome) = row;
        var library = ReadLibrary(imported);
        var run = Compile(Expand(Source(plan), cast: false), library).Run(allowAuthoredErrors: true);

        // act and assert
        await AssertValidAsync(run);
        Assert.Equal("Launch", (await ExecuteAsync(run, library)).Outcome);
        Assert.Equal(otherOutcome, (await ExecuteAsync(run, library, id: 2)).Outcome);
        Assert.Equal(otherOutcome, (await ExecuteAsync(run, library, id: 2, flag: false)).Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PreserveErrorHandling_When_TheSelectedArmFails(bool imported)
    {
        var library = ReadLibrary(imported);
        var mapped = Compile(
                Expand(
                    Source(
                        RootChoice
                            + ".MapError(e => e switch { Missing => new Denied(Id), Rejected => new NameTaken(Name), _ => e })"),
                    cast: false),
                library)
            .Run(allowAuthoredErrors: true);
        var recovered = Compile(
                Expand(
                    Source(
                        RootChoice
                            + ".OrElse(e => e switch { Missing => "
                            + "Ok(new Project(Id, \"Recovered\")), Rejected => Ok(new Project(Id, \"Retry\")), _ => e })"),
                    cast: false),
                library)
            .Run(allowAuthoredErrors: true);

        await AssertValidAsync(mapped);
        await AssertValidAsync(recovered);
        Assert.Equal("Denied", (await ExecuteAsync(mapped, library, id: 3)).Outcome);
        Assert.Equal("NameTaken", (await ExecuteAsync(mapped, library, flag: false)).Outcome);
        Assert.Equal("Recovered", (await ExecuteAsync(recovered, library, id: 3)).Outcome);
        Assert.Equal("Retry", (await ExecuteAsync(recovered, library, flag: false)).Outcome);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PreserveTheGuardAndItsAdvice_When_TheGuardIsInAnArm(bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var source = Source(UncheckedQuery + SelectChoice);

        // act
        var cast = Compile(Expand(source, cast: true), library).Run();
        var choice = Compile(Expand(source, cast: false), library).Run(allowAuthoredErrors: true);
        await AssertSameGuardDiagnostic(cast, choice);
        var repairedSource = source.Replace(
            "Rename(project, Name)",
            "CanWrite(project).Then(_ => Rename(project, Name))",
            StringComparison.Ordinal);
        var repaired = Compile(Expand(repairedSource, cast: false), library).Run(allowAuthoredErrors: true);

        // assert
        await AssertValidAsync(repaired);
        Assert.Equal(("Launch", true), await ExecuteAsync(repaired, library));
        Assert.Equal(("Denied", false), await ExecuteAsync(repaired, library, id: 2));
        Assert.Equal(("Draft", false), await ExecuteAsync(repaired, library, flag: false));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_ListErrorsAndRun_When_TheCheckedChoiceIsSuppressed(bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var source = Source(CheckedQuery + "from result in " + Choice + "! select result");

        // act
        var run = Compile(Expand(source, cast: false), library).Run(allowAuthoredErrors: true);

        // assert
        await AssertValidAsync(run);
        Assert.Equal(["Projects.Denied", "Projects.Missing", "Projects.NameTaken"], ContractErrors(run));
        Assert.Equal(("NameTaken", false), await ExecuteAsync(run, library, name: "Taken"));
    }

    public static MatrixTheoryData<string, bool> DataExpressions
        => new(
            [
                UncheckedQuery + "let child = " + Choice + " select project",
                "Load(Id).Map(project => " + Choice + ").Map(child => new Project(Id, Name))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(DataExpressions))]
    public async Task Generate_Should_RejectStepAsData_When_AnUncheckedArmIsHidden(string plan, bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);

        // act
        var run = Compile(Expand(Source(plan), cast: false), library).Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(
            await run.AnalyzeAsync(),
            static diagnostic => diagnostic is { Id: "FOAM205", Severity: DiagnosticSeverity.Error });
        Assert.Empty(Errors(run));
    }

    [Theory]
    [InlineData("Choice(Flag ? Ok(new Project(Id, Name)) : Ok(new Project(Id, \"Draft\")))")]
    [InlineData("Flow.Choice<Project>(choice: Flag ? Load(Id).Map(p => p with { Name = Name }) : Reject(Id))")]
    public async Task Generate_Should_Run_When_TheTypeIsInferredOrTheCallIsQualified(string plan)
    {
        foreach (var imported in new[] { false, true })
        {
            var library = ReadLibrary(imported);
            var run = Compile(Source(plan), library).Run(allowAuthoredErrors: true);

            await AssertValidAsync(run);
            Assert.Equal("Launch", (await ExecuteAsync(run, library)).Outcome);
        }
    }

    private static async Task AssertSameGuardDiagnostic(RunResult cast, RunResult choice)
    {
        var expected = Assert.Single(await cast.AnalyzeAsync());
        var actual = Assert.Single(await choice.AnalyzeAsync());
        Assert.Equal(("FOAM401", DiagnosticSeverity.Error), (actual.Id, actual.Severity));
        Assert.Equal(
            (expected.GetMessage(), LocationDetails(expected.Location)),
            (actual.GetMessage(), LocationDetails(actual.Location)));
        Assert.Equal(
            expected.AdditionalLocations.Select(LocationDetails),
            actual.AdditionalLocations.Select(LocationDetails));
        Assert.Equal(FoamProperties(expected), FoamProperties(actual));
        Assert.Contains("global::Projects.Steps.CanWrite(", actual.GetMessage(), StringComparison.Ordinal);
    }

    private static (
        LocationKind Kind,
        FileLinePositionSpan Line,
        FileLinePositionSpan Mapped,
        TextSpan Span) LocationDetails(Location location)
        => (location.Kind, location.GetLineSpan(), location.GetMappedLineSpan(), location.SourceSpan);

    private static IEnumerable<KeyValuePair<string, string?>> FoamProperties(Diagnostic diagnostic)
        => diagnostic
            .Properties.Where(static property => property.Key.StartsWith("foam.", StringComparison.Ordinal))
            .OrderBy(static property => property.Key, StringComparer.Ordinal);

    private static IEnumerable<Diagnostic> Errors(RunResult run)
        => run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);

    private static async Task AssertValidAsync(RunResult run)
    {
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    private static IEnumerable<string> ContractErrors(RunResult run)
    {
        var contract = Assert.Single(
            run.Output.GetTypeByMetadataName("App.Run")!.GetAttributes(),
            static attribute => attribute.AttributeClass?.Name == nameof(StepContractAttribute));
        return contract
            .ConstructorArguments[0]
            .Values.Select(static item => item.Value!.ToString()!)
            .Order(StringComparer.Ordinal);
    }

    private static Task<(string Outcome, bool Checked)> ExecuteAsync(
        RunResult run,
        RunResult? library,
        int id = 1,
        bool flag = true,
        string name = "Launch")
        => InvokeAsync<(string, bool)>(run, library, "App.Probe", [id, flag, name]);

    private static async Task<T> InvokeAsync<T>(RunResult run, RunResult? library, string probeType, object[] args)
    {
        var context = new AssemblyLoadContext(nameof(ChoiceTests), isCollectible: true);
        try
        {
            if (library is not null)
            {
                Load(context, library);
            }

            var probe = Load(context, run).GetType(probeType, throwOnError: true)!.GetMethod("Execute")!;
            return await (Task<T>)probe.Invoke(null, args)!;
        }
        finally
        {
            context.Unload();
        }
    }

    private static Assembly Load(AssemblyLoadContext context, RunResult run)
    {
        using var stream = new MemoryStream();
        var emit = run.Output.Emit(stream, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
        stream.Position = 0;
        return context.LoadFromStream(stream);
    }

    private static string Expand(string source, bool cast)
    {
        // Only the delimiters change; each authored operand keeps its original line and column.
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.CSharp15),
            cancellationToken: token);
        var changes = new List<TextChange>();
        foreach (var call in tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is GenericNameSyntax { Identifier.ValueText: "CHOICE" } name)
            {
                var type = name.TypeArgumentList.Arguments.Single();
                var args = call.ArgumentList;
                changes.Add(
                    new(
                        TextSpan.FromBounds(name.SpanStart, args.OpenParenToken.Span.End),
                        cast ? $"((IStep<{type}>)(" : $"Choice<{type}>  ("));
                changes.Add(new(args.CloseParenToken.Span, cast ? "))" : ") "));
            }
        }
        return tree.GetText(token).WithChanges(changes.OrderBy(static change => change.Span.Start)).ToString();
    }

    private static CompilationTest Compile(string source, RunResult? library, bool withTesting = false)
    {
        var test = new CompilationTest(
            source,
            reference: library?.EmitReference(),
            withTesting: withTesting,
            withImplementationOutput: true);
        if (library is null)
        {
            test.Add(Library, "Projects.cs");
        }

        return test;
    }

    private static RunResult? ReadLibrary(bool imported)
        => imported ? new CompilationTest(Library, "Projects").Run() : null;

    private static string Source(string plan, string annotation = "", string extra = "")
        => $$"""
            using System.Threading.Tasks;
            using Foam;
            using Projects;
            using static Foam.Flow;
            using static Projects.Steps;
            using static App.Steps;

            namespace App;

            [Step] public sealed partial record Run(int Id, bool Flag, string Name)
            {
                {{annotation}}
                private IStep<Project> Execute() => {{plan}};
            }

            {{extra}}

            public static class Probe
            {
                public static async Task<(string, bool)> Execute(int id, bool flag, string name)
                {
                    Result<Project> result = await new StepExecutor().ExecuteAsync((IStep<Project>)new Run(id, flag, name));
                    return result.IsOk ? (result.Value.Name, result.Value.Checked) : (result.Error.Type.Name, false);
                }
            }
            """;
}
