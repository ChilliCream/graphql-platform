using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class RetryTests
{
    private const string RetryOnly =
        """
        using Foam;
        using Foam.Resilience;
        using static Foam.Resilience.Schedule;
        using static Foam.Flow;
        using static Gateway.SExtensions;
        namespace Gateway;
        public record Busy;

        public static partial class S
        {
            [Step] public partial record RetryBusy<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => Next.Retry(On<Busy>(Recurs(2)));
            }
        }
        """;

    private const string Wrappers = RetryOnly + """

        public static partial class S
        {
            [Step] public partial record Resilient<T>(IStep<T> Next)
            {
                private IStep<T> Execute() => RetryBusy(Next).Timeout(System.TimeSpan.FromSeconds(3));
            }
        }
        """;

    private const string Caller =
        """
        using Foam;
        using Foam.Resilience;
        using static Foam.Resilience.Schedule;
        using Gateway;
        using static Foam.Flow;
        using static Gateway.SExtensions;
        using static App.SExtensions;
        namespace App;

        public static partial class S
        {
            [Step] public partial record Save { private Result<int> Execute() => Error(new Busy()); }
            [Step] public partial record Read { private Result<int> Execute() => Error(new Busy()); }
            [Step] public partial record Pure { private Result<int> Execute() => Ok(2); }
        }
        """;

    [Theory]
    [InlineData("PureWrapper", "Resilient(Pure())", "TimedOut")]
    [InlineData("WritingWrapper", "Resilient(Save())", "TimedOut,Busy")]
    [InlineData("RetryWrite", "Save().Retry(On<Busy>(Recurs(1)))", "Busy")]
    [InlineData("RetryInfallible", "Pure().Retry(On<Busy>(Recurs(1)))", "", "FOAM313")]
    [InlineData("RetryRead", "Read().Retry(On<Busy>(Recurs(1)))", "Busy")]
    [InlineData(
        "RetryByErrorData",
        "Read().Retry(On<Busy>(Recurs(1), when: error => error is not null, delay: error => System.TimeSpan.Zero))",
        "Busy")]
    [InlineData("Timeout", "Read().Timeout(System.TimeSpan.FromSeconds(5))", "TimedOut,Busy")]
    [InlineData("RetryTimeout", "Read().Timeout(System.TimeSpan.FromSeconds(2)).Retry(On<TimedOut>(Recurs(1)))", "TimedOut,Busy")]
    [InlineData("TimeoutAfterRetry", "Read().Retry(On<Busy>(Recurs(1))).Timeout(System.TimeSpan.FromSeconds(2))", "TimedOut,Busy")]
    [InlineData("RecoverAfterRetry", "Read().Retry(On<Busy>(Recurs(1))).OrElse(failure => failure switch { Busy => Pure(), _ => failure })", "")]
    [InlineData(
        "RetryAfterRecovery",
        "(Read().OrElse(failure => failure switch { Busy => Pure(), _ => failure })).Retry(On<Busy>(Recurs(1)))",
        "",
        "FOAM313")]
    [InlineData("NestedWrapper", "Resilient(Read())", "TimedOut,Busy")]
    public async Task Link_Should_CheckRetryAtTheCall_When_ChildEffectsBecomeKnown(
        string caseName,
        string body,
        string expected,
        string? warning = null)
    {
        // arrange
        var source = Caller + $$"""

            [Step]
            public partial record Run
            {
                private IStep<int> Execute() => {{body}};
            }
            """;
        var producer = new CompilationTest(Wrappers, "Gateway", withResilience: true).Run();
        var local = new CompilationTest(source, withResilience: true);
        local.Add(Wrappers, "Wrappers.cs");
        var consumer = new CompilationTest(source, reference: producer.EmitReference(true), withResilience: true);

        // act
        var localResult = local.Run();
        var importedResult = consumer.Run();

        // assert
        Assert.Empty(await producer.AnalyzeAsync());
        var localIssues = await AssertResultAsync(localResult);
        var importedIssues = await AssertResultAsync(importedResult);
        await localResult.GetSnapshot(caseName + "_Local", diagnostics: localIssues)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
        await importedResult.GetSnapshot(caseName + "_Imported", reference: producer, diagnostics: importedIssues)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);

        async Task<Diagnostic[]> AssertResultAsync(RunResult result)
        {
            Assert.Empty(result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));
            var issues = await result.AnalyzeAsync();
            AssertResult(result, issues, expected, warning);
            return issues;
        }
    }

    [Theory]
    [InlineData("Pure", "RetryBusy(Pure())", "")]
    [InlineData("Write", "RetryBusy(Save())", "Busy")]
    [InlineData("Read", "Read().RetryBusy()", "Busy")]
    public async Task Link_Should_CheckAnImportedWrapper_When_OptionalImplementationIsUnreferenced(
        string caseName,
        string body,
        string expected)
    {
        // arrange
        var producer = new CompilationTest(RetryOnly, "Gateway", withResilience: true).Run();
        var client = Caller.Replace("using Foam.Resilience;", "", StringComparison.Ordinal)
            .Replace("using static Foam.Resilience.Schedule;", "", StringComparison.Ordinal)
            + $$"""

            [Step]
            public partial record Run
            {
                private IStep<int> Execute() => {{body}};
            }
            """;
        var test = new CompilationTest(client, reference: producer.EmitReference(metadataOnly: true));

        // act
        var result = test.Run();

        // assert
        Assert.Empty(result.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(d => d.Severity >= DiagnosticSeverity.Warning));
        var issues = await result.AnalyzeAsync();
        AssertResult(result, issues, expected);
        await result.GetSnapshot(caseName, reference: producer, diagnostics: issues)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    private static void AssertResult(RunResult result, Diagnostic[] issues, string expected, string? warning = null)
    {
        Assert.Equal(warning is null ? [] : [warning], issues.Select(static issue => issue.Id));
        var error = result.Output.GetTypeByMetadataName("App.Run+Error");
        var cases =
            error
                ?.GetUnionCaseFactories()
                .SelectMany(ctor => ctor.Parameters)
                .Select(parameter => parameter.Type.Name)
                .Order()
                .ToArray()
            ?? [];
        Assert.Equal(expected.Split(',', StringSplitOptions.RemoveEmptyEntries).Order(), cases);
    }
}
