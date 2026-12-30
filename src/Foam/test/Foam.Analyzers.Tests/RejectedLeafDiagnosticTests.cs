namespace Foam.Analyzers.Tests;

public class RejectedLeafDiagnosticTests
{
    // Foam rejects the outcome of each leaf here, although the leaf can return the error.
    private const string Steps = """
        using Foam;
        using Foam.Resilience;
        using static Foam.Resilience.Schedule;
        using static Foam.Flow;
        using static App.Steps;
        namespace App;

        public sealed record Busy;
        public sealed record Stale;

        [Step] public sealed partial record Pure { private Result<int> Execute() => Ok(2); }
        [Step] public sealed partial record Helped
        {
            private static Result<int> Go() => Error(new Stale());

            private Result<int> Execute() => Go();
        }
        [Step] public sealed partial record Partly(bool Known)
        {
            private static Result<int> Go() => Error(new Stale());

            private Result<int> Execute() => Known ? Error(new Busy()) : Go();
        }
        [Step] public sealed partial record Untyped
        {
            private Result<int> Execute()
            {
                object error = new Stale();
                return Error(error);
            }
        }
        [Step] public sealed partial record Outer { private IStep<int> Execute() => Helped(); }

        """;

    [Theory]
    [InlineData("Create().OrElse(Pure())", "Validate()")]
    [InlineData("Flow.Validate(Create(), Pure()).Map((a, b) => a + b)", "Validate()")]
    [InlineData("Create().Retry(On<Stale>(Recurs(1)))", "Validate()")]
    [InlineData("Outer().OrElse(Pure())", "Validate()")]
    [InlineData("Create().OrElse(Pure())", "42")]
    public void Generate_Should_AvoidRecoveryWarnings_When_AResultOutcomeIsUnreliable(string body, string outcome)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            using Foam.Resilience;
            using static Foam.Resilience.Schedule;
            using static Foam.Flow;
            using static App.Steps;
            namespace App;
            public sealed record Stale;
            [Step] public sealed partial record Pure { private int Execute() => 2; }
            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => {{body}};
                private static IStep<int> Create() => Step(() => {{outcome}});
                private static Result<int> Validate() => Error(new Stale());
            }
            [Step] public sealed partial record Outer
            {
                private IStep<int> Execute() => Create();
                private static IStep<int> Create() => Step(() => Validate());
                private static Result<int> Validate() => Error(new Stale());
            }
            """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        Assert.Equal(outcome == "42" ? ["FOAM309"] : Array.Empty<string>(), run.GeneratorDiagnostics.Select(d => d.Id));
    }

    [Theory]
    // FOAM309
    [InlineData("Helped().OrElse(Pure())")]
    [InlineData("Untyped().OrElse(Pure())")]
    [InlineData("Outer().OrElse(Pure())")]
    // FOAM312
    [InlineData("Validate(Helped(), Pure()).Map((a, b) => a + b)")]
    [InlineData("Validate(Untyped(), Outer()).Map((a, b) => a + b)")]
    // FOAM313
    [InlineData("Helped().Retry(On<Stale>(Recurs(1)))")]
    [InlineData("Untyped().Retry(On<Stale>(Recurs(1)))")]
    [InlineData("Outer().Retry(On<Stale>(Recurs(1)))")]
    [InlineData("Partly(true).Retry(On<Stale>(Recurs(1)))")]
    [InlineData("Helped().Timeout(System.TimeSpan.FromSeconds(1)).Retry(On<Stale>(Recurs(1)))")]
    public async Task Generate_Should_ReportOnlyTheRejection_When_TheSourceIsARejectedLeaf(string body)
    {
        // arrange
        var test = new CompilationTest(
            Steps + $"[Step] public sealed partial record Run {{ private IStep<int> Execute() => {body}; }}",
            withResilience: true);

        // act
        var run = test.Run(allowAuthoredErrors: true);

        // assert
        var ids = (await run.AnalyzeAsync()).Select(static issue => issue.Id);
        Assert.Equal(["FOAM301", "FOAM301", "FOAM302"], ids);
    }
}
