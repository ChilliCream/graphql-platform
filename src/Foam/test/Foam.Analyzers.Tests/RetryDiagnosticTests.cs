using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class RetryDiagnosticTests
{
    private const string Steps = """
        using Foam;
        using Foam.Resilience;
        using static Foam.Resilience.Schedule;
        using static Foam.Flow;
        using static App.SExtensions;
        namespace App;

        public interface ITransient;
        public class Broken : ITransient;
        public class Disconnected : Broken;
        public sealed record Busy : ITransient;
        public sealed record Stale;
        public class Rejected<T>;
        public sealed class Refused : Rejected<int>;

        public static partial class S
        {
            [Step] public sealed partial record Load { private Result<int> Execute() => Error(new Busy()); }
            [Step] public sealed partial record Refuse { private Result<int> Execute() => Error(new Refused()); }
            [Step] public sealed partial record Either(bool Derived)
            {
                private Result<int> Execute() => Derived ? Error(new Disconnected()) : Error(new Broken());
            }
            [Step] public sealed partial record Check { private Result<int> Execute() => Error(new Stale()); }
            [Step] public sealed partial record Pure { private Result<int> Execute() => Ok(2); }
            [Step] public sealed partial record Drop { private Result<int> Execute() => Error(new Disconnected()); }
            [Step] public sealed partial record Widened { private Result<int> Execute() => Error<Broken>(new Disconnected()); }
            [Step] public sealed partial record Mapped
            {
                private static Broken Replace() => new Disconnected();

                private IStep<int> Execute() => Load().MapError(error => error switch { Busy => Replace(), _ => error });
            }
        }
        """;

    private const string Handwritten = """

        public sealed record Handwritten : IStep<int>
        {
            public IPlan<int> Plan => throw new System.NotSupportedException();
        }
        """;

    [Theory]
    [InlineData(
        "Validate(Load(), Check()).Retry(On<Busy>(Recurs(3))).Map((a, b) => a + b)",
        "On<Busy>(Recurs(3))",
        "App.Busy",
        "Validate(Load(), Check())",
        "'Foam.ValidationFailed'")]
    [InlineData("Load().Retry(On<Stale>(Recurs(1)))", "On<Stale>(Recurs(1))", "App.Stale", "Load()", "'App.Busy'")]
    [InlineData(
        "Load().Retry(On<Stale>(Recurs(1), when: error => true, delay: error => null))",
        "On<Stale>(Recurs(1), when: error => true, delay: error => null)",
        "App.Stale",
        "Load()",
        "'App.Busy'")]
    [InlineData(
        "Load().Retry(when: On<Stale>(Recurs(1)))",
        "On<Stale>(Recurs(1))",
        "App.Stale",
        "Load()",
        "'App.Busy'")]
    [InlineData("Load().Retry<int, Stale>(new(Recurs(1)))", "new(Recurs(1))", "App.Stale", "Load()", "'App.Busy'")]
    [InlineData(
        "Load().Retry(new RetryOn<Stale>(Recurs(1)))",
        "new RetryOn<Stale>(Recurs(1))",
        "App.Stale",
        "Load()",
        "'App.Busy'")]
    [InlineData(
        "Load().Timeout(System.TimeSpan.FromSeconds(1)).Retry(On<Stale>(Recurs(1)))",
        "On<Stale>(Recurs(1))",
        "App.Stale",
        "Load().Timeout(System.TimeSpan.FromSeconds(1))",
        "'App.Busy', 'Foam.Resilience.TimedOut'")]
    [InlineData(
        "Widened().Retry(On<Disconnected>(Recurs(1)))",
        "On<Disconnected>(Recurs(1))",
        "App.Disconnected",
        "Widened()",
        "'App.Broken'")]
    [InlineData(
        "Mapped().Retry(On<Stale>(Recurs(1)))",
        "On<Stale>(Recurs(1))",
        "App.Stale",
        "Mapped()",
        "'App.Broken'")]
    public void Generate_Should_ReportFOAM313AtTheArgument_When_TheSourceCannotFailWithTheError(
        string body,
        string argument,
        string error,
        string source,
        string errors)
    {
        // arrange
        var test = CreateRun(body);

        // act
        var run = test.Run();

        // assert
        AssertWarning(
            run,
            argument,
            $"'Retry' in 'App.Run' never retries '{error}'. '{source}' can fail only with {errors}. "
                + $"Retry an error from that list, or move the 'Retry' to the step that fails with '{error}'.");
    }

    [Theory]
    [InlineData(
        "Drop().Retry(On<Broken>(Recurs(1)))",
        "App.Broken",
        "Drop()",
        "'App.Disconnected'",
        "'App.Disconnected'",
        "Retry 'App.Disconnected' instead.")]
    [InlineData(
        "Load().Retry(On<ITransient>(Recurs(1)))",
        "App.ITransient",
        "Load()",
        "'App.Busy'",
        "'App.Busy'",
        "Retry 'App.Busy' instead.")]
    [InlineData(
        "Either(true).Retry(On<ITransient>(Recurs(1)))",
        "App.ITransient",
        "Either(true)",
        "'App.Broken', 'App.Disconnected'",
        "'App.Broken', 'App.Disconnected'",
        "Retry one of 'App.Broken', 'App.Disconnected' instead.")]
    [InlineData(
        "Load().Then(_ => Check()).Retry(On<ITransient>(Recurs(1)))",
        "App.ITransient",
        "Load().Then(_ => Check())",
        "'App.Busy', 'App.Stale'",
        "'App.Busy'",
        "Retry 'App.Busy' instead.")]
    [InlineData(
        "Refuse().Retry(On<Rejected<int>>(Recurs(1)))",
        "App.Rejected<System.Int32>",
        "Refuse()",
        "'App.Refused'",
        "'App.Refused'",
        "Retry 'App.Refused' instead.")]
    [InlineData(
        "Load().Retry(On<object>(Recurs(1)))",
        "System.Object",
        "Load()",
        "'App.Busy'",
        "'App.Busy'",
        "Retry 'App.Busy' instead.")]
    // A mapped error is tagged with its runtime type, so the listed type is not the advice.
    [InlineData(
        "Mapped().Retry(On<ITransient>(Recurs(1)))",
        "App.ITransient",
        "Mapped()",
        "'App.Broken'",
        "'App.Broken'",
        "Retry the type that the failure has at run time.")]
    public void Generate_Should_NameTheDerivedErrors_When_TheRetryNamesABaseOfThem(
        string body,
        string error,
        string source,
        string errors,
        string derived,
        string advice)
    {
        // arrange
        var test = CreateRun(body);

        // act
        var run = test.Run();

        // assert
        var argument = body[(body.IndexOf("Retry(", StringComparison.Ordinal) + "Retry(".Length)..^1];
        AssertWarning(
            run,
            argument,
            $"'Retry' in 'App.Run' never retries '{error}'. '{source}' can fail only with {errors}. "
                + $"'Retry' matches the error type exactly, so '{error}' does not match {derived}. {advice}");
    }

    [Theory]
    // No listed error derives from the generic base with another argument.
    [InlineData("Refuse().Retry(On<Rejected<string>>(Recurs(1)))", "App.Rejected<System.String>", "App.Refused")]
    [InlineData("Load().Retry(On<Broken>(Recurs(1)))", "App.Broken", "App.Busy")]
    public void Generate_Should_AdviseAListedError_When_TheRetryNamesAnUnrelatedType(
        string body,
        string error,
        string listed)
    {
        // arrange
        var test = CreateRun(body);

        // act
        var run = test.Run();

        // assert
        var source = body[..body.IndexOf(".Retry", StringComparison.Ordinal)];
        var argument = body[(body.IndexOf("Retry(", StringComparison.Ordinal) + "Retry(".Length)..^1];
        AssertWarning(
            run,
            argument,
            $"'Retry' in 'App.Run' never retries '{error}'. '{source}' can fail only with '{listed}'. "
                + $"Retry an error from that list, or move the 'Retry' to the step that fails with '{error}'.");
    }

    [Theory]
    [InlineData("Load().Retry(On<Stale>(Recurs(1)))", "FOAM313")]
    [InlineData("new Handwritten().Retry(On<Stale>(Recurs(1)))", "FOAM601")]
    public async Task Generate_Should_CheckARetry_When_TheStepIsAMochaMessage(string body, string id)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + Handwritten
                + $$"""

                [Step] public sealed partial record Run : Mocha.Mediator.IQuery<Run.Result>
                {
                    private IStep<int> Execute() => {{body}};
                }
                """,
            withResilience: true,
            withMocha: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(id, Assert.Single(await run.AnalyzeAsync()).Id);
    }

    [Fact]
    public void Generate_Should_AdviseRemovingTheRetry_When_TheSourceCannotFail()
    {
        // arrange
        var test = CreateRun("Pure().Retry(On<Busy>(Recurs(1)))");

        // act
        var run = test.Run();

        // assert
        AssertWarning(
            run,
            "On<Busy>(Recurs(1))",
            "'Retry' in 'App.Run' never retries 'App.Busy'. 'Pure()' cannot fail. Remove the 'Retry' call.");
    }

    [Fact]
    public void Generate_Should_ReportFOAM313AtTheArgument_When_TheRetryOnValueIsAnInput()
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + """

                [Step] public sealed partial record Run(RetryOn<Stale> When)
                {
                    private IStep<int> Execute() => Load().Retry(When);
                }
                """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        AssertWarning(
            run,
            "When",
            "'Retry' in 'App.Run' never retries 'App.Stale'. 'Load()' can fail only with 'App.Busy'. "
                + "Retry an error from that list, or move the 'Retry' to the step that fails with 'App.Stale'.");
    }

    [Theory]
    [InlineData("Load().Retry(On<Busy>(Recurs(1)))")]
    [InlineData("Load().Then(_ => Check()).Retry(On<Stale>(Recurs(1)))")]
    // A base type that is listed itself is matched exactly.
    [InlineData("Either(true).Retry(On<Broken>(Recurs(1)))")]
    // A bare mapped error is tagged with its runtime type, which can be below the listed type.
    [InlineData("Mapped().Retry(On<Disconnected>(Recurs(1)))")]
    [InlineData("Mapped().Retry(On<Broken>(Recurs(1)))")]
    [InlineData("Validate(Load(), Check()).Retry(On<ValidationFailed>(Recurs(1))).Map((a, b) => a + b)")]
    [InlineData("Load().Timeout(System.TimeSpan.FromSeconds(1)).Retry(On<TimedOut>(Recurs(1)))")]
    public async Task Generate_Should_NotReportFOAM313_When_TheSourceCanFailWithTheError(string body)
    {
        // arrange
        var test = CreateRun(body);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("new Handwritten().Retry(On<Stale>(Recurs(1)))")]
    [InlineData("new Handwritten().Retry(On<object>(Recurs(1)))")]
    [InlineData("Load().Then(_ => new Handwritten()).Retry(On<Stale>(Recurs(1)))")]
    [InlineData("Load().MapError(error => error switch { Busy => Unknown(), _ => error }).Retry(On<Stale>(Recurs(1)))")]
    [InlineData("Composed().Retry(On<Stale>(Recurs(1)))")]
    public async Task Generate_Should_NotReportFOAM313_When_TheErrorsOfTheSourceAreNotKnown(string body)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + Handwritten
                + $$"""

                public static partial class S
                {
                    [Step] public sealed partial record Composed { private IStep<int> Execute() => new Handwritten(); }
                }
                [Step] public sealed partial record Run
                {
                    private static object Unknown() => new Stale();

                    private IStep<int> Execute() => {{body}};
                }
                """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_NotReportFOAM313_When_AWrapperRetriesItsChild()
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + """

                public static partial class S
                {
                    [Step] public sealed partial record Repeat<T>(IStep<T> Next)
                    {
                        private IStep<T> Execute() => Next.Retry(On<Stale>(Recurs(1)));
                    }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => Repeat(Pure()); }
                """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("Missing().Retry(On<Stale>(Recurs(1)))", "FOAM210")]
    [InlineData("Faulty().Retry(On<Stale>(Recurs(1)))", "FOAM210")]
    [InlineData("Pure().OrElse(error => error switch { _ => Load().Retry(On<Stale>(Recurs(1))) })", "FOAM309")]
    public async Task Generate_Should_NotReportFOAM313_When_TheRetryDependsOnAnotherFinding(string body, string id)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""

                public static partial class S
                {
                    [Step] public sealed partial record Faulty { private IStep<int> Execute() => Missing(); }
                }
                [Step] public sealed partial record Run { private IStep<int> Execute() => {{body}}; }
                """,
            withResilience: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var ids = (await run.AnalyzeAsync()).Select(static issue => issue.Id).ToArray();
        Assert.Contains(id, ids);
        Assert.DoesNotContain("FOAM313", ids);
    }

    [Theory]
    [InlineData("Walk(Depth - 1).Retry(On<Busy>(Recurs(1)))", 0)]
    [InlineData("Back(Depth - 1).Retry(On<Busy>(Recurs(1)))", 0)]
    [InlineData("Walk(Depth - 1).Retry(On<Stale>(Recurs(1)))", 1)]
    public async Task Generate_Should_CheckARetryAgainstAllErrors_When_TheSourceIsRecursive(string body, int warnings)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""

                public static partial class S
                {
                    [Step] public sealed partial record Walk(int Depth)
                    {
                        private IStep<int> Execute() => Depth == 0 ? Load() : {{body}};
                    }
                    [Step] public sealed partial record Back(int Depth)
                    {
                        private IStep<int> Execute() => Walk(Depth);
                    }
                }
                """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        AssertCompiles(run);
        var issues = await run.AnalyzeAsync();
        Assert.Equal(warnings, issues.Length);
        Assert.All(issues, static issue => Assert.Equal("FOAM313", issue.Id));
    }

    [Theory]
    [InlineData("On<Busy>", 0)]
    [InlineData("On<Stale>", 1)]
    [InlineData("On<ITransient>", 1)]
    [InlineData("On<object>", 1)]
    public async Task Generate_Should_CheckARetryAgainstTheContract_When_TheSourceIsInAReference(
        string on,
        int warnings)
    {
        // arrange
        var producer = new CompilationTest(Steps, "Producer", withResilience: true).Run();
        producer.AssertValid();
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Foam.Resilience;
            using static Foam.Resilience.Schedule;
            using App;
            using static App.SExtensions;
            namespace Client;

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => Load().Retry({{on}}(Recurs(1)));
            }
            [Step] public sealed partial record Bounded
            {
                private IStep<int> Execute() => Mapped().Retry(On<Disconnected>(Recurs(1)));
            }
            """,
            reference: producer.EmitReference(metadataOnly: true),
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        AssertCompiles(run);
        Assert.Equal(warnings, (await run.AnalyzeAsync()).Count(static issue => issue.Id == "FOAM313"));
    }

    [Fact]
    public async Task Generate_Should_NotReportFOAM313_When_AnotherLibraryDeclaresRetry()
    {
        // arrange
        var producer = new CompilationTest(
            """
            using Foam;
            namespace Gateway;

            public static partial class S
            {
                [Step] public sealed partial record Retry<T, TError>(IStep<T> Next, int Times)
                {
                    private IStep<T> Execute() => Next;
                }
            }
            """,
            "Gateway").Run();
        producer.AssertValid();
        var test = new CompilationTest(
            """
            using Foam;
            using Gateway;
            using static Foam.Flow;
            using static App.SExtensions;
            namespace App;

            public sealed record Stale;

            public static partial class S
            {
                [Step] public sealed partial record Pure { private Result<int> Execute() => Ok(2); }
            }
            [Step] public sealed partial record Run { private IStep<int> Execute() => Pure().Retry<int, Stale>(2); }
            """,
            reference: producer.EmitReference(metadataOnly: true));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public void Generate_Should_SuppressFOAM313_When_APragmaDisablesIt()
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + """

                [Step] public sealed partial record Run
                {
                #pragma warning disable FOAM313
                    private IStep<int> Execute() => Pure().Retry(On<Busy>(Recurs(1)));
                #pragma warning restore FOAM313
                }
                """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        Assert.All(run.GeneratorDiagnostics, static issue => Assert.True(issue.IsSuppressed));
    }

    private static CompilationTest CreateRun(string body)
        => new(
            Steps + $"\n[Step] public sealed partial record Run {{ private IStep<int> Execute() => {body}; }}",
            withResilience: true);

    private static void AssertWarning(RunResult run, string argument, string message)
    {
        var warning = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM313", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(message + DiagnosticMessages.Docs("FOAM313"), warning.GetMessage());
        var text = warning.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
        Assert.Equal(argument, text.ToString(warning.Location.SourceSpan));
        AssertCompiles(run);
    }

    private static void AssertCompiles(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(static issue => issue.Severity >= DiagnosticSeverity.Warning));
}
