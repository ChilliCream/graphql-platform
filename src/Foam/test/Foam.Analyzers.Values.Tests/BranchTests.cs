using System.Reflection;
using System.Runtime.Loader;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;

namespace Foam.Analyzers.Tests;

public sealed partial class BranchTests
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

        public static partial class S
        {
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
        }

        """;

    private const string CheckedQuery = "from project in Load(Id) where CanWrite(project) ";
    private const string UncheckedQuery = "from project in Load(Id) ";
    private const string AnswerQuery = UncheckedQuery + "from allowed in Ask(project) ";
    private const string RenameBranch = "Flag ? Rename(project, Name) : Ok(project)";
    private const string SelectPair = "select BRANCH<Project>(" + RenameBranch + ")";
    private const string RootPair = "BRANCH<Project>(Flag ? Load(Id) : Reject(Id))";
    private const string InferredPair = "BRANCH<Project>(Flag ? RUN(Load(Id)) : Reject(Id))";
    private const string RootBranch = "(Flag ? Ok(Load(Id)) : Reject(Id))";

    public static TheoryData<string, string, string, string> EquivalentPlans
        => new()
        {
            { "conditional in query", CheckedQuery + SelectPair, "", "Launch" },
            {
                "switch in query",
                CheckedQuery + "select BRANCH<Project>(Id switch { 1 => Rename(project, Name), _ => Ok(project) })",
                "",
                "Launch"
            },
            {
                "conditional in Then",
                "Load(Id).Do(project => CanWrite(project)).Then(project => BRANCH<Project>(" + RenameBranch + "))",
                "",
                "Launch"
            },
            {
                "switch in Then",
                "Load(Id).Do(project => CanWrite(project))"
                    + ".Then(p => BRANCH<Project>(Id switch { 1 => Rename(p, Name), _ => Ok(p) }))",
                "",
                "Launch"
            },
            { "conditional body", RootPair, "", "Draft" },
            { "switch body", "BRANCH<Project>(Flag switch { true => Load(Id), _ => Reject(Id) })", "", "Draft" },
            {
                "nested arm",
                CheckedQuery
                    + "select BRANCH<Project>(Flag ? "
                    + "Id switch { 1 => Rename(project, Name), _ => Ok(project) } : Reject(Id))",
                "",
                "Launch"
            },
            {
                "conditional pattern variable",
                CheckedQuery
                    + "select BRANCH<Project>(project is { Name: var text } p && Flag "
                    + "? Rename(p, text + Name) : Ok(project))",
                "",
                "DraftLaunch"
            },
            {
                "switch pattern and when",
                CheckedQuery
                    + "select BRANCH<Project>(project switch "
                    + "{ { Name: var text } p when Flag => RUN(Rename(p, text + Name)), _ => Reject(Id) })",
                "",
                "DraftLaunch"
            },
            {
                "nullable value",
                "from found in Find(Id) select BRANCH<Project>(found switch { null => Reject(Id), var p => Ok(p) })",
                "",
                "Draft"
            },
            {
                "ForEach body",
                "ForEach(new[] { Id }, id => BRANCH<Project>(Flag ? RUN(Load(id)) : Reject(id))).Map(all => all[0])",
                "",
                "Draft"
            },
            { "WhenAll child", "WhenAll(" + InferredPair + ", Load(Id)).Map((first, _) => first)", "", "Draft" },
            { "Using body", "Using(Open(), stream => " + InferredPair + ")", "", "Draft" },
            {
                "wrapper body",
                "App.S.Pick<Project>(Load(Id), Flag)",
                """
                    public static partial class S
                    {
                        [Step] public sealed partial record Pick<T>(IStep<T> Next, bool Flag)
                        {
                            private IStep<T> Execute() => BRANCH<T>(Flag ? Next : Next);
                        }
                    }
                    """,
                "Draft"
            },
            { "suppressed", CheckedQuery + SelectPair + "!", "", "Launch" }
        };

    [Theory]
    [MemberData(nameof(EquivalentPlans))]
    public async Task Generate_Should_MatchTheCast_When_TheSameBranchIsComposed(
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
            var branch = Compile(Expand(source, cast: false), library).Run(allowAuthoredErrors: true);

            // assert
            cast.AssertValid();
            branch.AssertValid();
            var castFiles = Generated(cast, site).ToArray();
            var branchFiles = Generated(branch, site).ToArray();
            Assert.Equal(castFiles.Select(file => file.Name), branchFiles.Select(file => file.Name));
            foreach (var (left, right) in castFiles.Zip(branchFiles))
            {
                Assert.Equal(left.Text, right.Text);
            }
            Assert.Equal(expected, (await ExecuteAsync(branch, library)).Outcome);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Generate_Should_PreserveWrapperCalls_When_ABranchSuppliesTheChild(bool imported)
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
                                Projects.S.Load load => $"Load({load.Id})",
                                Projects.S.Reject reject => $"Reject({reject.Id})",
                                Projects.S.Keep<Project> => "Keep<Project>",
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
        var source = Source("Keep<Project>(" + RootPair + ")", extra: probe);

        // act
        var cast = Compile(Expand(source, cast: true), library, withTesting: true).Run();
        var branch = Compile(Expand(source, cast: false), library, withTesting: true).Run();

        // assert
        await AssertValidAsync(cast);
        await AssertValidAsync(branch);
        AssertWrapperSourceParity(cast, branch);
        Assert.Equal(["Projects.Missing", "Projects.Rejected"], ContractErrors(cast));
        Assert.Equal(ContractErrors(cast), ContractErrors(branch));
        await AssertWrapperExecutionParity(cast, branch, library);
    }

    private static void AssertWrapperSourceParity(RunResult cast, RunResult branch)
    {
        const string site = "wrapper child";
        const string planFile = "Foam.PlanNodes.App.Run.0";
        var call = WrapperChildBranchCall();
        var text = branch.GetSource(planFile);
        var normalized = call.Replace(text, "((IStep<Project>)$1)");

        // The two branches each keep their authored spelling in the wrapper's factory call.
        Assert.Equal(2, call.Matches(text).Count);
        Assert.Equal(
            Generated(cast, site),
            Generated(branch, site)
                .Select(file => file.Name == $"{site}: {planFile}.g.cs" ? (file.Name, normalized) : file));
    }

    [GeneratedRegex(@"(?<=Keep<Project>\() +(\(__child2?_+\)) *(?=\);)")]
    private static partial Regex WrapperChildBranchCall();

    private static async Task AssertWrapperExecutionParity(RunResult cast, RunResult branch, RunResult? library)
    {
        var castRuns = await InvokeAsync<(bool Compiled, string Result, string[] Calls)[]>(
            cast,
            library,
            "App.WrapperProbe",
            []);
        var branchRuns = await InvokeAsync<(bool Compiled, string Result, string[] Calls)[]>(
            branch,
            library,
            "App.WrapperProbe",
            []);

        Assert.Equal([true, true, true, false, false, false], branchRuns.Select(static run => run.Compiled));
        Assert.Equal(
            castRuns.Select(static run => (run.Compiled, run.Result)),
            branchRuns.Select(static run => (run.Compiled, run.Result)));
        Assert.Equal(
            branchRuns.Take(3).Select(static run => run.Result),
            branchRuns.Skip(3).Select(static run => run.Result));
        Assert.Equal(
            ["Load(1)", "Load(3)", "Reject(2)"],
            branchRuns.Take(3).Select(static run => Assert.Single(run.Calls, static call => call != "Keep<Project>")));
        Assert.All(castRuns.Zip(branchRuns), static pair => Assert.Equal(pair.First.Calls, pair.Second.Calls));
    }

    private static IEnumerable<(string Name, string Text)> Generated(RunResult run, string site)
        => run
            .Result.GeneratedSources.OrderBy(static file => file.HintName, StringComparer.Ordinal)
            .Select(file => ($"{site}: {file.HintName}", file.SourceText.ToString()));

    public static MatrixTheoryData<(string Plan, string Expected), bool> RejectedPlans
        => new(
            [
                (UncheckedQuery + "select " + RenameBranch, "FOAM401"),
                (UncheckedQuery + "from result in " + RenameBranch + " select result", "FOAM401"),
                (
                    UncheckedQuery
                        + "select Id switch "
                        + "{ 1 => CanWrite(project).Then(_ => Rename(project, Name)), _ => Rename(project, Name) }",
                    "FOAM401"),
                (AnswerQuery + "select allowed || Flag ? Rename(project, Name) : Ok(project)", "FOAM401"),
                (AnswerQuery + "select allowed ? Ok(project) : Rename(project, Name)", "FOAM401"),
                (
                    UncheckedQuery
                        + "from check in Flag ? CanWrite(project) : Ok() "
                        + "from result in Rename(project, Name) select result",
                    "FOAM401"),
                (UncheckedQuery + "select Flag ? CanWrite(project).Map(_ => project) : Ok(project)", "FOAM402"),
                (RootBranch + ".OrElse(e => e switch { Missing => Ok(new Project(Id, Name)) })", "FOAM310"),
                (UncheckedQuery + "select (" + RenameBranch + ")!", "FOAM401"),
                (UncheckedQuery + "select Flag ? (" + RenameBranch + ") : Ok(project)", "FOAM401"),
                (UncheckedQuery + "from result in Rename(project, Name) select result", "FOAM401"),
                ("Load(Id).Then(project => Keep<Project>(" + RenameBranch + "))", "FOAM401")
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(RejectedPlans))]
    public async Task Generate_Should_ReportTheExistingDiagnostic_When_ABranchFailsAPlanRule(
        (string Plan, string Expected) row,
        bool imported)
    {
        // arrange
        var (plan, id) = row;
        var library = ReadLibrary(imported);
        var annotation = id == "FOAM402" ? "[return: Ensures<Writable>]" : "";

        // act
        var run = Compile(Source(plan, annotation), library).Run(allowAuthoredErrors: true);

        // assert
        var diagnostic = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal((id, DiagnosticSeverity.Error), (diagnostic.Id, diagnostic.Severity));
        Assert.Empty(Errors(run));
    }

    public static MatrixTheoryData<(string Plan, string Expected), bool> AcceptedPlans
        => new(
            [
                (AnswerQuery + "select allowed ? Rename(project, Name) : Ok(project)", "Draft"),
                (AnswerQuery + "from result in allowed ? Rename(project, Name) : Ok(project) select result", "Draft"),
                (AnswerQuery + "select allowed && Flag ? Rename(project, Name) : Ok(project)", "Draft"),
                (UncheckedQuery + "select Flag && project.IsWritable() ? Rename(project, Name) : Ok(project)", "Draft"),
                (
                    UncheckedQuery
                        + "from check in Flag ? CanWrite(project) : CanWrite(project).Then(_ => Ok()) "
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
        var run = Compile(Source(plan), library).Run(allowAuthoredErrors: true);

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
        // arrange
        var library = ReadLibrary(imported);
        var map = Compile(
            Source(
                RootBranch
                    + ".MapError(e => e switch "
                    + "{ Missing => new Denied(Id), Rejected => new NameTaken(Name), _ => e })"),
            library);
        var recover = Compile(
            Source(
                RootBranch
                    + ".OrElse(e => e switch { Missing => "
                    + "Ok(new Project(Id, \"Recovered\")), Rejected => Ok(new Project(Id, \"Retry\")), _ => e })"),
            library);

        // act
        var mapped = map.Run(allowAuthoredErrors: true);
        var recovered = recover.Run(allowAuthoredErrors: true);

        // assert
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
        var source = Source(UncheckedQuery + SelectPair);

        // act
        var cast = Compile(Expand(source, cast: true), library).Run();
        var branch = Compile(Expand(source, cast: false), library).Run(allowAuthoredErrors: true);
        await AssertSameGuardDiagnostic(cast, branch);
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
    public async Task Generate_Should_ListErrorsAndRun_When_TheCheckedBranchIsSuppressed(bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);
        var source = Source(CheckedQuery + "select (" + RenameBranch + ")!");

        // act
        var run = Compile(source, library).Run(allowAuthoredErrors: true);

        // assert
        await AssertValidAsync(run);
        Assert.Equal(["Projects.Denied", "Projects.Missing", "Projects.NameTaken"], ContractErrors(run));
        Assert.Equal(("NameTaken", false), await ExecuteAsync(run, library, name: "Taken"));
    }

    public static MatrixTheoryData<string, bool> DataExpressions
        => new(
            [
                UncheckedQuery + "let child = " + RenameBranch + " select project",
                "Load(Id).Map(project => " + RenameBranch + ").Map(child => new Project(Id, Name))"
            ],
            [false, true]);

    [Theory]
    [MemberData(nameof(DataExpressions))]
    public async Task Generate_Should_RejectStepAsData_When_AnUncheckedArmIsHidden(string plan, bool imported)
    {
        // arrange
        var library = ReadLibrary(imported);

        // act
        var run = Compile(Source(plan), library).Run(allowAuthoredErrors: true);

        // assert
        Assert.Contains(
            await run.AnalyzeAsync(),
            static diagnostic => diagnostic is { Id: "FOAM205", Severity: DiagnosticSeverity.Error });
        Assert.Empty(Errors(run));
    }

    [Theory]
    [InlineData("Flag ? Ok(new Project(Id, Name)) : Ok(new Project(Id, \"Draft\"))")]
    [InlineData("Flag ? Load(Id).Map(p => p with { Name = Name }) : Reject(Id)")]
    public async Task Generate_Should_Run_When_ABranchMixesOutcomesOrChains(string plan)
    {
        foreach (var imported in new[] { false, true })
        {
            // arrange
            var library = ReadLibrary(imported);
            var test = Compile(Source(plan), library);

            // act
            var run = test.Run(allowAuthoredErrors: true);

            // assert
            await AssertValidAsync(run);
            Assert.Equal("Launch", (await ExecuteAsync(run, library)).Outcome);
        }
    }

    private static async Task AssertSameGuardDiagnostic(RunResult cast, RunResult branch)
    {
        var expected = Assert.Single(await cast.AnalyzeAsync());
        var actual = Assert.Single(await branch.AnalyzeAsync());
        Assert.Equal(("FOAM401", DiagnosticSeverity.Error), (actual.Id, actual.Severity));
        Assert.Equal(
            (expected.GetMessage(), LocationDetails(expected.Location)),
            (actual.GetMessage(), LocationDetails(actual.Location)));
        Assert.Equal(
            expected.AdditionalLocations.Select(LocationDetails),
            actual.AdditionalLocations.Select(LocationDetails));
        Assert.Equal(FoamProperties(expected), FoamProperties(actual));
        Assert.Contains("global::Projects.S.CanWrite(", actual.GetMessage(), StringComparison.Ordinal);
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
        var context = new AssemblyLoadContext(nameof(BranchTests), isCollectible: true);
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
        // Pad both spellings so the operands keep their line and column.
        var token = TestContext.Current.CancellationToken;
        var tree = CSharpSyntaxTree.ParseText(
            source,
            new CSharpParseOptions(LanguageVersion.CSharp15),
            cancellationToken: token);
        var changes = new List<TextChange>();
        foreach (var call in tree.GetRoot(token).DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            if (call.Expression is GenericNameSyntax { Identifier.ValueText: "BRANCH" } name)
            {
                var type = name.TypeArgumentList.Arguments.Single();
                var prefix = $"((IStep<{type}>)(";
                var args = call.ArgumentList;
                changes.Add(
                    new(
                        TextSpan.FromBounds(name.SpanStart, args.OpenParenToken.Span.End),
                        cast ? prefix : new string(' ', prefix.Length - 1) + "("));
                changes.Add(new(args.CloseParenToken.Span, cast ? "))" : ") "));
            }
            else if (call.Expression is IdentifierNameSyntax { Identifier.ValueText: "RUN" } arm)
            {
                var args = call.ArgumentList;
                changes.Add(
                    new(TextSpan.FromBounds(arm.SpanStart, args.OpenParenToken.Span.End), cast ? " (  " : " Ok("));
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
            using static Projects.SExtensions;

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
