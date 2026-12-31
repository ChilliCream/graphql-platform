using System.Globalization;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class RecoveredErrorTests
{
    [Fact]
    public async Task Generate_Should_ReportAnIncompleteCallerSwitch_When_RecoveryChangesItsError()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            using static Reservation.SExtensions;

            namespace Reservation;

            internal sealed record Missing;
            internal sealed record Denied;
            internal sealed record RetryLater;

            public static partial class S
            {
                [Step]
                internal sealed partial record FindSeat(int Id)
                {
                    private Result<int> Execute() => Id switch
                    {
                        0 => Error(new Missing()),
                        1 => Error(new Denied()),
                        _ => Ok(Id)
                    };
                }
            }

            [Step]
            internal sealed partial record ReserveSeat(int Id)
            {
                private IStep<int> Execute() => FindSeat(Id).OrElse(failure => failure switch { Missing => (Result<int>)Error(new Denied()), _ => failure });
            }
            """;
        var test = new CompilationTest(source);
        test.Add("""
            namespace Reservation;

            internal static class Caller
            {
                public static int GetStatusCode(ReserveSeat.Error error) => error switch
                {
                    Denied => 403,
                    null => throw new System.InvalidOperationException()
                };
            }
            """, "Caller.cs");
        var before = test.Run();
        before.AssertValid();
        test.Replace(
            "Steps.cs",
            source.Replace(
                "(Result<int>)Error(new Denied())",
                "(Result<int>)Error(new RetryLater())",
                StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var issue = Assert.Single(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal("CS8509", issue.Id);
        Assert.Equal("Caller.cs", issue.Location.GetLineSpan().Path);
        Assert.Equal(
            "The switch expression does not handle all possible values of its input type (it is not exhaustive). "
            + "For example, the pattern 'Reservation.RetryLater' is not covered.",
            issue.GetMessage(CultureInfo.InvariantCulture));
        await run.GetSnapshot(previous: before, diagnostics: [issue])
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
