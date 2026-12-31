using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class GuardedReadTests
{
    private const string Library = """
        using System;
        using Foam;
        namespace Library;

        public sealed class Ready;
        public sealed class Audit;
        public sealed record Box(S.Work Work);
        public static partial class S
        {
            [Step] public sealed partial record Work([Requires<Ready>] int Value) { private int Execute() => Value; }
            [Step, Requires<Audit>] public sealed partial record Scoped { private int Execute() => 1; }
            [Step] public sealed partial record OpenWork<T>([Requires(nameof(T))] int Value)
            {
                private int Execute() => Value;
            }
            [Step] public readonly partial record struct Quick([Requires<Ready>] int Value)
            {
                private int Execute() => Value;
            }
            [Step] public sealed partial record Seed(int Value) { private int Execute() => Value; }
            [Step] public sealed partial record Accept(object? Value) { private int Execute() => 1; }
            [Step] public sealed partial record AcceptWork(Work Value) { private int Execute() => 1; }
            [Step] public sealed partial record Hold<T>(T Value) { private T Execute() => Value; }
            [Step] public sealed partial record Pass(IStep<int> Child) { private IStep<int> Execute() => Child; }
            [Step] public sealed partial record AcceptFunc(Func<Work> Make) { private int Execute() => 1; }
            [Step] public sealed partial record AcceptDelegate(Delegate Make, int Value) { private int Execute() => 1; }
        }
        """;

    private static readonly Lazy<MetadataReference> s_reference = new(() =>
        new CompilationTest(Library, "Library").Run().EmitReference()
    );

    [Theory]
    [InlineData("own")]
    [InlineData("referenced")]
    [InlineData("mixed")]
    public async Task Analyze_Should_ReportWhenAValuePassesOnAGuardedStep(string setup)
    {
        (string Body, string Site)[] cases =
        [
            ("Accept(Stored)", "Stored"),
            ("AcceptWork(Input)", "Input"),
            ("Accept(_instance)", "_instance"),
            ("Accept(Property)", "Property"),
            ("Accept(Items[0])", "Items[0]"),
            ("Accept(Box?.Work)", "Box?.Work"),
            ("Accept(QuickInput)", "QuickInput"),
            ("Accept((object?)null ?? Stored)", "Stored"),
            ("Accept((object)Stored)", "Stored"),
            ("Accept(new[] { Stored })", "Stored"),
            ("Accept((Stored, 1))", "Stored"),
            ("Accept(new Box(Stored))", "Stored"),
            ("AcceptFunc(Maker)", "Maker"),
            ("AcceptDelegate(MakeMaybe, 7)", "MakeMaybe"),
            ("Accept(MakeMaybe(7)!)", "MakeMaybe(7)"),
            ("Accept(Stored.Map(r => r))", "Stored"),
            ("Accept(Pass(Stored))", "Stored"),
            ("Accept(from r in Stored select r)", "Stored"),
            ("Accept(Ok(1).Then(_ => Stored))", "Stored"),
            ("ForEach(Items, s => AcceptWork(s)).Map(_ => 1)", "s"),
            ("from items in Ok(Items) from r in AcceptWork(items[0]) select r", "items[0]"),
            ("AcceptFunc(() => { var s = Stored; return s; })", "Stored")
        ];
        var seed = setup == "mixed" ? "LocalSeed" : "Seed";
        var bodies = cases
            .Select(row => $"{seed}(Id).Then(_ => {row.Body})")
            .Append($"Box is {{ Work: var s }} ? AcceptWork(s) : {seed}(Id)");
        var run = Compile(bodies, setup);

        var errors = await Errors(run);

        Assert.Equal(
            cases.Select(static row => ("FOAM205", row.Site)).Append(("FOAM205", "s")),
            errors.Select(static issue => (issue.Id, Span(issue))));
        Assert.StartsWith("'Stored' passes on an unexecuted step", errors[0].GetMessage());
        Assert.Contains("The step requires 'Library.Ready'.", errors[0].GetMessage(), StringComparison.Ordinal);
        Assert.Contains(
            "Call the step in the composition and pass on its returned value instead.",
            errors[0].GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("own")]
    [InlineData("referenced")]
    [InlineData("mixed")]
    public async Task Analyze_Should_AcceptObservingAGuardedStepAndPassingAWholeContainer(string setup)
    {
        var run = Compile(
            [
                "Seed(Stored.Value)",
                "Seed(Items[0].Value)",
                "Seed(Box?.Work.Value ?? 1)",
                "Seed(nameof(Stored).Length + nameof(MakeMaybe).Length)",
                "Seed(Stored is { Value: 7 } ? 1 : 0)",
                "Seed(Box?.Work is Library.S.Work ? 1 : 0)",
                "Seed(Stored == Input || Test(Stored) ? 1 : 0)",
                "Seed($\"{Stored}\".Length)",
                "Accept(Items)",
                "Accept(Pair)",
                "Accept(Box)",
                "Accept(MakeObject(7))",
                "ForEach(Items, s => Seed(s.Value)).Map(_ => 1)"
            ],
            setup);

        run.AssertValid();
        Assert.Empty(await Errors(run));
    }

    [Theory]
    [InlineData("own")]
    [InlineData("referenced")]
    [InlineData("mixed")]
    public async Task Analyze_Should_ReportThis_When_ACompositionPassesItselfAsData(string setup)
    {
        var body = setup == "mixed" ? "LocalSeed(Value).Then(_ => Accept(this))" : "Accept(this)";
        var declarations = $$"""
            [Step] public sealed partial record Self([Requires<Ready>] int Value)
            {
                private IStep<int> Execute() => {{body}};
            }
            """;
        var issue = Assert.Single(await Errors(Compile([], setup, declarations: declarations)));
        Assert.Equal("FOAM205", issue.Id);
        Assert.Equal("this", Span(issue));
    }

    [Theory]
    [InlineData("Hold(Stored).Then(s => s)")]
    [InlineData("Seed(Id).Map(_ => Stored).Then(s => s)")]
    public async Task Generate_Should_ReportTheComposedRead_When_TheAnalyzerAlsoReportsTheSource(string body)
    {
        // arrange
        var run = Compile([body], "referenced");

        // act
        var errors = await Errors(run);

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.Result.Diagnostics).Id);
        Assert.Equal([("FOAM205", "Stored"), ("FOAM401", "s")], errors.Select(issue => (issue.Id, Span(issue))));
    }

    [Theory]
    [InlineData("Ok(Stored).Then(s => s)")]
    [InlineData("Ok(Stored).Map(s => s).Then(s => s)")]
    public async Task Generate_Should_ReportOnlyTheGuard_When_OkComposesAStoredStep(string body)
    {
        // arrange
        var run = Compile([body], "referenced");

        // act
        var errors = await Errors(run);

        // assert
        var issue = Assert.Single(errors);
        Assert.Equal("FOAM401", issue.Id);
        Assert.Equal("Stored", Span(issue));
    }

    [Theory]
    [InlineData("Hold(HandStored).Then(s => s)", true)]
    [InlineData("new RunObject(HandStored)", false)]
    public async Task Analyze_Should_ReportARead_When_AReferencedStepHasAHandwrittenContract(string body, bool composed)
    {
        // arrange
        var library =
            Library
            + "\n"
            + """
                [StepContract([]), Requires<Ready>]
                public sealed record Hand(int Value) : IStep<int>
                {
                    private static readonly Plan<Hand, int> s_plan = new(PlanNode.LeafAsync<Hand, int>(
                        static (ref step, _) => new System.Threading.Tasks.ValueTask<Result<int>>(Flow.Ok(step.Value)),
                        CallContract.Empty,
                        []));
                    public IPlan<int> Plan => s_plan;
                }

                [Step]
                public sealed partial record RunObject(object Value)
                {
                    private async System.Threading.Tasks.ValueTask<int> Execute(StepContext context)
                        => (await context.InvokeAsync((IStep<int>)Value)).Value;
                }
                """;
        var reference = new CompilationTest(library, "Library").Run().EmitReference();
        var run = Compile(
            [],
            "referenced",
            reference,
            $$"""
            [Step]
            public sealed partial record Job
            {
                private static readonly Hand HandStored = new(7);
                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var errors = await Errors(run);

        // assert
        Assert.Equal(
            composed ? [("FOAM205", "HandStored"), ("FOAM401", "s")] : [("FOAM205", "HandStored")],
            errors.Select(issue => (issue.Id, Span(issue))));
    }

    [Fact]
    public async Task Analyze_Should_AcceptANestedMember_When_ItIsUsedInAPropertyPattern()
    {
        // arrange
        var run = Compile(
            [],
            "referenced",
            declarations: """
            public sealed record Holder(Library.S.Work Step, Holder? Next);

            [Step]
            public sealed partial record Start(int Value)
            {
                private int Execute() => Value;
            }

            [Step]
            public sealed partial record Job(Holder Holder)
            {
                private IStep<int> Execute() => new Start(Holder is { Next.Step: not null } ? 1 : 2);
            }
            """);

        // act
        var errors = await Errors(run);

        // assert
        run.AssertValid();
        Assert.Empty(errors);
    }

    [Theory]
    [InlineData("Accept(Identity(Stored))", "FOAM206")]
    [InlineData("Seed(Id).Then((Func<int, IStep<int>>)Make)", "FOAM201")]
    public async Task Analyze_Should_ReportOnlyOneError_When_AGuardedValueIsPassedThroughAComposition(
        string body,
        string id)
    {
        var run = Compile([body], "referenced");
        Assert.Equal(id, Assert.Single(await Errors(run)).Id);
    }

    [Theory]
    [InlineData("Provide(ScopedStep, new Audit())", "FOAM401", "Library.Audit")]
    [InlineData("Constructed", "FOAM401", "App.Job0.Secret")]
    public async Task Analyze_Should_NameTheRequirement_When_AStoredStepIsComposed(
        string body,
        string id,
        string condition)
    {
        var issue = Assert.Single(await Errors(Compile([body], "referenced")));
        Assert.Equal(id, issue.Id);
        Assert.Contains(
            $"requires '{condition}'. Foam checks the conditions of a step only where the composition calls it. Call the step in the composition.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Stored")]
    [InlineData("Accept(Work(7))")]
    [InlineData("Accept(Stored)")]
    public async Task Analyze_Should_RequireTheCondition_When_ItsAssemblyIsNotReferenced(string body)
    {
        var condition = new CompilationTest("namespace Conditions; public sealed class Ready;", "Conditions")
            .Run()
            .EmitReference();
        var library = Library.Replace("Requires<Ready>", "Requires<Conditions.Ready>", StringComparison.Ordinal);
        var reference = new CompilationTest(library, "Library", condition).Run().EmitReference();
        var issue = Assert.Single(await Errors(Compile([body], "referenced", reference)));
        Assert.Equal("FOAM205", issue.Id);
        Assert.Contains("'Conditions.Ready'", issue.GetMessage(), StringComparison.Ordinal);
    }

    private static async Task<Diagnostic[]> Errors(RunResult run)
        => (await run.AnalyzeAsync()).Where(static issue => issue.Severity == DiagnosticSeverity.Error).ToArray();

    private static string Span(Diagnostic issue)
        => Assert
            .IsType<SyntaxTree>(issue.Location.SourceTree, exactMatch: false)
            .GetText(TestContext.Current.CancellationToken)
            .ToString(issue.Location.SourceSpan);

    private static RunResult Compile(
        IEnumerable<string> bodies,
        string setup,
        MetadataReference? reference = null,
        string? declarations = null)
    {
        var jobs = string.Join(
            '\n',
            bodies.Select(
                (body, index) =>
                    $$"""
                    [Step] public sealed partial record Job{{index}}(int Id, Library.S.Work Input, Box? Box, Library.S.Quick? QuickInput)
                    {
                        private static readonly Library.S.Work Stored = new(7);
                        private readonly Library.S.Work _instance = new(7);
                        private static readonly Library.S.Work[] Items = [Stored];
                        private static (Library.S.Work Step, int Count) Pair => (Stored, 1);
                        private static readonly Func<Library.S.Work> Maker = () => Stored;
                        private static readonly Library.S.Scoped ScopedStep = new();
                        private static readonly Library.S.OpenWork<Secret> Constructed = new(7);
                        private sealed class Secret;
                        private Library.S.Work Property => Stored;
                        private static Library.S.Work Make(int value) => new(value);
                        private static Library.S.Quick? MakeMaybe(int value) => new(value);
                        private static object MakeObject(int value) => new Library.S.Work(value);
                        private static T Identity<T>(T value) => value;
                        private static bool Test(object value) => true;
                        private IStep<int> Execute() => {{body}};
                    }
                    """));
        var test = new CompilationTest(
            $$"""
            using System;
            using Foam;
            using Library;
            using static Foam.Flow;
            using static Library.SExtensions;
            using static App.SExtensions;
            namespace App;
            public static partial class S
            {
                [Step] public sealed partial record LocalSeed(int Value) { private int Execute() => Value; }
            }
            {{declarations}}
            {{jobs}}
            """,
            "App",
            reference: setup == "own" ? null : reference ?? s_reference.Value);
        if (setup == "own")
        {
            test.Add(Library, "Library.cs");
        }

        return test.Run(allowAuthoredErrors: true);
    }
}
