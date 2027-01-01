using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

public sealed class ValidateGeneratorTests
{
    private const string Signup = """
        using Foam;
        using static Foam.Flow;
        using static Accounts.SExtensions;
        namespace Accounts;

        public sealed record Missing;
        public sealed record Denied;
        public static partial class S
        {
            [Step] public readonly partial record struct ParseName(string Name)
            {
                private Result<string> Execute() => Name.Length > 0 ? Ok(Name) : Error(new Missing());
            }
            [Step] public readonly partial record struct ParseAge(int Age)
            {
                private Result<int> Execute() => Age > 0 ? Ok(Age) : Error(new Denied());
            }
            [Step] public readonly partial record struct Register(string Name, int Age)
            {
                private string Execute() => Name + Age;
            }
        }
        [Step] public readonly partial record struct SignUp(string Name, int Age)
        {
            private IStep<string> Execute()
                => Validate(ParseName(Name), ParseAge(Age)).Then((name, age) => Register(name, age));
        }
        """;

    private const string Body = "Validate(ParseName(Name), ParseAge(Age)).Then((name, age) => Register(name, age))";

    private const string NoBranchSucceeds =
        "Validate(Ok(1).Then<int, Result<Unit>>(_ => Error(new Denied())), "
        + "Ok(2).Then<int, Result<Unit>>(_ => Error(new Denied())))";

    private const string Amounts = """
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;
        namespace Stock;

        public sealed record Amount(int Value);
        public sealed record Negative;
        public sealed class Positive;
        public static partial class S
        {
            [Step] public sealed partial record Check([Ensures<Positive>] Amount Amount)
            {
                private static bool IsPositive([Proves<Positive>] Amount amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new Negative());
            }
            [Step] public readonly partial record struct Read([Requires<Positive>] Amount Amount)
            {
                private int Execute() => Amount.Value;
            }
            [Step] public readonly partial record struct Load(string Name)
            {
                private string Execute() => Name;
            }
        }
        [Step] public sealed partial record Collect(Amount Amount, string Name)
        {
            private IStep<int> Execute() => BODY;
        }
        """;

    private const string Handwritten = """
        using Foam;
        using static Foam.Flow;
        using static Accounts.SExtensions;
        namespace Accounts;

        public sealed record Handwritten : IStep<int>
        {
            private static readonly Plan<Handwritten, int> s_plan = new(
                PlanNode.Ok<Handwritten, int>(static (ref _, _) => 1));

            IPlan<int> IStep<int>.Plan => s_plan;
        }
        public static partial class S
        {
            [Step] public readonly partial record struct ParseAge(int Age)
            {
                private Result<int> Execute() => Ok(Age);
            }
        }
        """;

    [Fact]
    public async Task Generate_Should_EmitNodesAndInlineBranches_When_AStepUsesValidate()
    {
        // arrange
        var test = new CompilationTest(Signup);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var step = run.Output.GetTypeByMetadataName("Accounts.SignUp");
        Assert.NotNull(step);
        Assert.Single(step.GetMembers("RunAsync"));
        var generated = run.GetSource("Foam.PlanNodes.Accounts.SignUp.0");
        Assert.Contains("PlanNode.Validate([", generated);
        Assert.Contains("global::Foam.ValidationErrors", generated);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_DeclareOnlyValidationFailed_When_TheStepsHaveDeclaredErrors()
    {
        // arrange
        var test = new CompilationTest(Signup);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertCases(run, "Accounts.SignUp+Error", "ValidationFailed");
    }

    [Theory]
    [InlineData("", null)]
    [InlineData(", Missing => \"missing\"", "CS8121")]
    public void Generate_Should_CompleteTheCallerSwitch_When_ItMatchesTheValueAndValidationFailed(
        string extraArm,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + $$"""

                public static class Caller
                {
                    public static async System.Threading.Tasks.Task<string> Call(IStepExecutor executor)
                        => await executor.ExecuteAsync(new SignUp("a", 1)) switch
                        {
                            string value => value,
                            ValidationFailed => "invalid"{{extraArm}}
                        };
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issues = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning)
            .Select(static diagnostic => diagnostic.Id);
        Assert.Equal(expected is null ? [] : [expected], issues);
    }

    [Theory]
    [InlineData("MapError(error => error switch { ValidationFailed failed => new Invalid(failed.Errors) })", "Invalid")]
    [InlineData("OrElse(error => error switch { ValidationFailed failed => Ok(\"\") })", null)]
    public async Task Generate_Should_HandleOnlyValidationFailed_When_AHandlerFollowsValidate(
        string handler,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Signup.Replace(Body, Body + "." + handler, StringComparison.Ordinal)
                + "\npublic sealed record Invalid(System.Collections.Immutable.ImmutableArray<object> Errors);");

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        // The suppressor removes C#'s warning for a switch over 'object' that covers every error of a closed source.
        var diagnostics = await run
            .Output.WithAnalyzers(FoamAnalyzerSet.All)
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain(diagnostics, d => d.Severity >= DiagnosticSeverity.Warning && !d.IsSuppressed);
        if (expected is null)
        {
            Assert.Null(run.Output.GetTypeByMetadataName("Accounts.SignUp+Error"));
        }
        else
        {
            AssertCases(run, "Accounts.SignUp+Error", expected);
        }
    }

    [Fact]
    public async Task Generate_Should_AskForValidationFailed_When_AHandlerMatchesAnErrorOfABranch()
    {
        // arrange
        var test = new CompilationTest(
            Signup.Replace(
                Body,
                Body + ".OrElse(error => error switch { Missing => Ok(\"\") })",
                StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(await run.AnalyzeAsync());
        Assert.Contains("ValidationFailed", issue.GetMessage());
    }

    [Theory]
    [InlineData("Validate(new Handwritten(), ParseAge(1)).Map((a, b) => a + b)")]
    [InlineData("Validate(Validate(new Handwritten(), ParseAge(1)), ParseAge(2)).Map((a, b) => a.Item1 + b)")]
    public void Generate_Should_CloseTheContract_When_ABranchIsAHandwrittenStep(string body)
    {
        // arrange
        var test = new CompilationTest(
            Handwritten
                + $$"""

                [Step] public readonly partial record struct Total
                {
                    private IStep<int> Execute() => {{body}};
                }
                public static class Caller
                {
                    public static async System.Threading.Tasks.Task<int> Call(IStepExecutor executor)
                        => await executor.ExecuteAsync(new Total()) switch { int value => value, ValidationFailed => 0 };
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertCases(run, "Accounts.Total+Error", "ValidationFailed");
    }

    [Theory]
    [InlineData("Validate(new Handwritten(), ParseAge(1)).Map((a, b) => a + b)", "Total.Result", true)]
    [InlineData("new Handwritten().Then(value => ParseAge(value))", "int", false)]
    public async Task Generate_Should_RegisterTheMessage_When_ValidateClosesAHandwrittenStep(
        string body,
        string response,
        bool registers)
    {
        // arrange
        var test = new CompilationTest(
            Handwritten
                + $$"""

                [Step] public sealed partial record Total : Mocha.Mediator.IQuery<{{response}}>
                {
                    private IStep<int> Execute() => {{body}};
                }
                """,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        var diagnostics = await run.AnalyzeAsync();
        if (registers)
        {
            run.AssertValid();
            Assert.Empty(diagnostics);
            Assert.NotNull(run.Output.GetTypeByMetadataName("Accounts.Total+Handler"));
        }
        else
        {
            Assert.Equal("FOAM601", Assert.Single(diagnostics).Id);
        }
    }

    [Theory]
    [InlineData("Validate(Check(Amount), Read(Amount)).Map((_, value) => value)", "FOAM401")]
    [InlineData("Validate(Check(Amount), Load(Name)).Then((_, _) => Read(Amount))", null)]
    [InlineData("Check(Amount).Then(_ => Validate(Read(Amount), Check(Amount))).Map((value, _) => value)", null)]
    public void Generate_Should_HoldTheFactsOfABranch_When_TheWholeGroupSucceeded(string body, string? expected)
    {
        // arrange
        var test = new CompilationTest(Amounts.Replace("BODY", body, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        if (expected is null)
        {
            run.AssertValid();
        }
        else
        {
            Assert.Equal(expected, Assert.Single(run.GeneratorDiagnostics).Id);
        }
    }

    [Fact]
    public void Generate_Should_KeepASlotForUnit_When_ABranchIsACheck()
    {
        // arrange
        var test = new CompilationTest(
            Amounts.Replace(
                "BODY",
                "Validate(Check(Amount), Load(Name)).Map((_, name) => name.Length)",
                StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Contains("(global::Foam.Unit, global::System.String)", run.GetSource("Foam.PlanNodes.Stock.Collect.0"));
    }

    [Theory]
    [InlineData("Map((a, b, c, d, e, f, g, h) => a + c + e + g + b.Length + d.Length + f.Length + h.Length)")]
    [InlineData("Then((a, b, c, d, e, f, g, h) => Register(b + d + f + h, a + c + e + g))")]
    [InlineData("Do((a, b, c, d, e, f, g, h) => Note(b)).Map((a, b, c, d, e, f, g, h) => a + h.Length)")]
    public void Generate_Should_BindEveryValue_When_ValidateHasEightBranches(string continuation)
    {
        // arrange
        const string group =
            "Validate(ParseAge(1), ParseName(\"a\"), ParseAge(2), ParseName(\"b\"), "
            + "ParseAge(3), ParseName(\"c\"), ParseAge(4), ParseName(\"d\"))";
        var result = continuation.StartsWith("Then", StringComparison.Ordinal) ? "string" : "int";
        var test = new CompilationTest(
            Signup
                + $$"""

                public static partial class S
                {
                    [Step] public readonly partial record struct Note(string Name)
                    {
                        private Unit Execute() => default;
                    }
                }
                [Step] public readonly partial record struct Eight
                {
                    private IStep<{{result}}> Execute() => {{group}}.{{continuation}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertCases(run, "Accounts.Eight+Error", "ValidationFailed");
    }

    [Fact]
    public void Generate_Should_OrderTheValuesByParameter_When_TheBranchesAreNamed()
    {
        // arrange
        var test = new CompilationTest(
            Signup.Replace(
                "Validate(ParseName(Name), ParseAge(Age))",
                "Validate(second: ParseAge(Age), first: ParseName(Name))",
                StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Validate(Refuse(), Ok(2)).Map((a, b) => a + b)", null)]
    [InlineData("Validate(Refuse(), Refuse()).Map((a, b) => a + b)", null)]
    [InlineData("Validate(Ok(1), Refuse()).Then((_, _) => Ok(1))", null)]
    [InlineData("Validate(Ok(1).Then<int, Result<Unit>>(_ => Error(new Denied())), Ok(2)).Map((_, b) => b)", null)]
    [InlineData("Validate(Ok(1), Ok(2)).Map((a, b) => a + b)", "FOAM312")]
    [InlineData(NoBranchSucceeds + ".Then((_, _) => Ok(1))", null)]
    [InlineData(NoBranchSucceeds + ".Map((_, _) => 1)", null)]
    [InlineData(NoBranchSucceeds + ".Map((_, _) => 1).OrElse(error => error switch { _ => Ok(2) })", null)]
    public void Generate_Should_CompileWithoutCompilerWarnings_When_ABranchCannotSucceedOrCannotFail(
        string body,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + $$"""

                public static partial class S
                {
                    [Step] public readonly partial record struct Refuse
                    {
                        private Result<int> Execute() => Error(new Denied());
                    }
                }
                [Step] public readonly partial record struct Total
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(expected is null ? [] : [expected], run.GeneratorDiagnostics.Select(static issue => issue.Id));
        AssertCompiles(run);
    }

    [Fact]
    public void Generate_Should_CompileOnlyAnAsynchronousMethod_When_ABranchIsAsynchronous()
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + """

                public static partial class S
                {
                    [Step] public readonly partial record struct ParseLater(int Age)
                    {
                        private async System.Threading.Tasks.ValueTask<Result<int>> Execute()
                        {
                            await System.Threading.Tasks.Task.Yield();
                            return Ok(Age);
                        }
                    }
                }
                [Step] public readonly partial record struct Total(int Age)
                {
                    private IStep<int> Execute() => Validate(ParseAge(Age), ParseLater(Age)).Map((a, b) => a + b);
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var step = run.Output.GetTypeByMetadataName("Accounts.Total");
        Assert.NotNull(step);
        var generated = run.GetSource("Foam.PlanNodes.Accounts.Total.0");
        Assert.Contains("global::Foam.ValidationErrors", generated);
        Assert.Contains(".WithCompiledAsync(", generated);
    }

    [Theory]
    [InlineData("Validate(Ok(Name), Ok(Age))", ".Map((name, age) => name + age)", 2)]
    [InlineData("Validate(Ok(Name), Ok(Age), Ok(1))", ".Map((name, age, one) => name + (age + one))", 3)]
    public void Generate_Should_ReportFOAM312AtTheCall_When_NoBranchCanFail(
        string group,
        string continuation,
        int count)
    {
        // arrange
        var test = new CompilationTest(Signup.Replace(Body, group + continuation, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        var warning = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM312", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(
            "'Validate' in 'Accounts.SignUp' collects the errors of steps that have none. "
                + $"None of the {count} steps can fail. "
                + "Run the steps with 'from' clauses, or use 'WhenAll' to run them at the same time."
                + DiagnosticMessages.Docs("FOAM312"),
            warning.GetMessage());
        var text = warning.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(group, text.ToString(warning.Location.SourceSpan));
        AssertCompiles(run);
        Assert.Null(run.Output.GetTypeByMetadataName("Accounts.SignUp+Error"));
    }

    [Theory]
    [InlineData("Validate(ParseName(Name), Ok(Age)).Map((name, age) => name + age)")]
    [InlineData("Validate(Ok(Name), ParseAge(Age)).Map((name, age) => name + age)")]
    [InlineData("Validate(Validate(ParseName(Name), Ok(Age)), Ok(1)).Map((a, b) => a.Item1 + b)")]
    [InlineData("Validate(Ok(Name).Then(name => ParseName(name)), Ok(1)).Map((name, one) => name + one)")]
    public void Generate_Should_NotReportFOAM312_When_ABranchCanFail(string body)
    {
        // arrange
        var test = new CompilationTest(Signup.Replace(Body, body, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("Validate(new Handwritten(), new Handwritten()).Map((a, b) => a + b)")]
    [InlineData("Validate(new Handwritten(), Ok(1)).Map((a, b) => a + b)")]
    public void Generate_Should_NotReportFOAM312_When_ABranchHasOpenErrors(string body)
    {
        // arrange
        var test = new CompilationTest(
            Handwritten
                + $$"""

                [Step] public readonly partial record struct Total
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    // Every row declares Endless, whose own FOAM203 comes first.
    [InlineData("Validate(new Endless(1), Ok(1))", new[] { "FOAM203" })]
    [InlineData("Validate(Ok(1), S.Typo())", new[] { "FOAM203", "FOAM210" })]
    [InlineData("Validate(Ok(1), Unsupported())", new[] { "FOAM203", "FOAM201", "FOAM206", "FOAM212" })]
    public async Task Generate_Should_ReportOnlyTheError_When_ABranchHasOne(string group, string[] ids)
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + $$"""

                [Step] public sealed partial record Endless(int Depth)
                {
                    private IStep<int> Execute() => new Endless(Depth - 1);
                }
                [Step] public readonly partial record struct Total
                {
                    internal static IStep<int> Unsupported() => Ok(1);

                    private IStep<int> Execute() => {{group}}.Map((a, b) => a + b);
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(ids, (await run.AnalyzeAsync()).Select(static issue => issue.Id));
    }

    // Only the base case fails, which the analysis of a recursive group does not know in its first round.
    [Theory]
    [InlineData("Validate(new Walk(Depth - 1), Ok(Depth))")]
    [InlineData("Validate(Ok(Depth), new Walk(Depth - 1))")]
    [InlineData("Validate(new Back(Depth - 1), Ok(Depth))")]
    public async Task Generate_Should_NotReportFOAM312_When_ARecursiveBranchCanFail(string group)
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + $$"""

                [Step] public sealed partial record Walk(int Depth)
                {
                    private IStep<int> Execute() => Depth == 0 ? ParseAge(0) : {{group}}.Map((a, b) => a + b);
                }
                [Step] public sealed partial record Back(int Depth)
                {
                    private IStep<int> Execute() => new Walk(Depth);
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    // As with FOAM309, only a cycle that Foam rejects keeps the warning back.
    [Fact]
    public void Generate_Should_ReportFOAM312_When_ARecursiveStepCannotFail()
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + """

                [Step] public sealed partial record Count(int Depth)
                {
                    private IStep<int> Execute()
                        => Depth == 0 ? Ok(0) : Validate(new Count(Depth - 1), Ok(Depth)).Map((a, b) => a + b);
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM312", Assert.Single(run.GeneratorDiagnostics).Id);
        AssertCompiles(run);
    }

    [Fact]
    public void Generate_Should_ReportOnlyFOAM309_When_TheGroupIsInAHandlerThatNeverRuns()
    {
        // arrange
        var test = new CompilationTest(
            Signup.Replace(
                Body,
                "Ok(1).OrElse(_ => Validate(Ok(2), Ok(3)).Map((a, b) => a + b)).Map(sum => Name + sum)",
                StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM309", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_SuppressFOAM312_When_APragmaDisablesIt()
    {
        // arrange
        var test = new CompilationTest(
            "#pragma warning disable FOAM312\n"
                + Signup.Replace(
                    Body,
                    "Validate(Ok(Name), Ok(Age)).Map((name, age) => name + age)",
                    StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        var warning = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM312", warning.Id);
        Assert.True(warning.IsSuppressed);
        AssertCompiles(run);
    }

    [Fact]
    public void Generate_Should_PublishValidationFailed_When_ABranchRecurses()
    {
        // arrange
        var test = new CompilationTest(
            Signup
                + """

                [Step] public sealed partial record Sum(int Depth)
                {
                    private IStep<int> Execute()
                        => Depth == 0 ? Ok(0) : Validate(new Sum(Depth - 1), ParseAge(Depth)).Map((rest, age) => rest + age);
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        AssertCases(run, "Accounts.Sum+Error", "ValidationFailed");
    }

    [Theory]
    [InlineData("Validate(Child, ParseAge(1)).Map((a, b) => a + b)")]
    [InlineData("Validate(ParseAge(1), Child.Then(value => ParseAge(value))).Map((a, b) => a + b)")]
    [InlineData("Validate(Validate(Child, ParseAge(1)), ParseAge(2)).Map((a, b) => a.Item1 + b)")]
    public void Generate_Should_ReportOnlyFOAM507_When_ValidateRunsTheWrapperChild(string body)
    {
        // arrange
        var test = new CompilationTest(Wrapper(body));

        // act
        var run = test.Run();

        // assert
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM507", error.Id);
        Assert.Equal(
            "'Validate' in 'Wrap' collects errors from child 'Child'. The child's error set is open inside the wrapper. "
                + "Handle the error after calling 'Wrap', where the child's errors are known."
                + DiagnosticMessages.Docs("FOAM507"),
            error.GetMessage());
    }

    [Fact]
    public void Generate_Should_AcceptTheWrapper_When_ItsChildRunsAfterValidate()
    {
        // arrange
        var test = new CompilationTest(Wrapper("Validate(ParseAge(1), ParseAge(2)).Then((_, _) => Child)"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Fact]
    public async Task Generate_Should_NotWarn_When_BranchesShareAScopedResource()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Accounts.SExtensions;
            namespace Accounts;

            public sealed record Transaction;
            public sealed record Closed;
            public static partial class S
            {
                [Step] public readonly partial record struct ReadTransaction
                {
                    private Result<int> Execute([Scoped] Transaction transaction)
                        => transaction is null ? Error(new Closed()) : Ok(1);
                }
            }
            [Step] public readonly partial record struct ReadTwice
            {
                private IStep<int> Execute()
                    => Provide(Validate(ReadTransaction(), ReadTransaction()), new Transaction()).Map((a, b) => a + b);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public void Generate_Should_ComposeTheStep_When_AnApplicationStepIsNamedValidate()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Jobs.SExtensions;
            namespace Accounts;
            [Step] public readonly partial record struct Total
            {
                private IStep<int> Execute() => Validate(2, 3);
            }
            """);
        test.Add(
            """
            using Foam;
            namespace Jobs;
            public static partial class S
            {
                [Step] public readonly partial record struct Validate(int Count, int Width)
                {
                    private int Execute() => Count * Width;
                }
            }
            """,
            "Jobs.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.DoesNotContain("PlanNode.Validate", run.GetSource("Foam.PlanNodes.Accounts.Total.0"));
    }

    [Theory]
    [InlineData("Validate(Now(2).Retry(Once()), Now(3).Retry(Once())).Map((a, b) => a + b)")]
    [InlineData("Validate(Later(2).Retry(Once()), Later(3).Retry(Once())).Map((a, b) => a + b)")]
    [InlineData("Validate(Now(2).Retry(Once()), Later(3).Retry(Once())).Then((a, b) => Ok(a + b))")]
    [InlineData(
        "Validate(Now(2).Timeout(TimeSpan.FromMinutes(1)), Later(3).Timeout(TimeSpan.FromMinutes(1)))"
            + ".Map((a, b) => a + b)")]
    [InlineData("Validate(Now(2).Retry(Once()), Ok(3)).Map((a, b) => a + b)")]
    [InlineData(
        "Validate(Validate(Now(1).Retry(Once()), Now(2).Retry(Once())), Now(2))"
            + ".Map((pair, c) => pair.Item1 + pair.Item2 + c)")]
    public async Task Generate_Should_TypeTheBranchesFromTheirChildren_When_ValidateCallsWrappers(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Resilience;
            using static Foam.Resilience.Schedule;
            using static Foam.Flow;
            using static Policy;
            using static SExtensions;
            public sealed record Busy;
            public static class Policy
            {
                public static RetryOn<Busy> Once() => On<Busy>(Recurs(1));
            }
            public static partial class S
            {
                [Step] public partial record Now(int Value)
                {
                    private Result<int> Execute() => Value > 0 ? Ok(Value) : Error(new Busy());
                }
                [Step] public partial record Later(int Value)
                {
                    private async Task<Result<int>> Execute()
                    {
                        await Task.Yield();
                        return Value > 0 ? Ok(Value) : Error(new Busy());
                    }
                }
            }
            [Step] public partial record Read { private IStep<int> Execute() => {{body}}; }
            """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    private static string Wrapper(string body)
        => Signup
        + $$"""

            [Step] public sealed partial record Wrap(IStep<int> Child)
            {
                private IStep<int> Execute() => {{body}};
            }
            """;

    private static void AssertCompiles(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));

    private static void AssertCases(RunResult run, string union, string expected)
    {
        var error = run.Output.GetTypeByMetadataName(union);
        Assert.NotNull(error);
        Assert.Equal(
            [expected],
            error.GetUnionCaseFactories().Select(static factory => factory.Parameters[0].Type.Name));
    }
}
