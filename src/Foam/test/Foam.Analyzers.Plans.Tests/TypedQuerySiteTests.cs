using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class TypedQuerySiteTests
{
    private const string Source = """
        using Foam;
        using Number = System.Int32;
        using static Foam.Flow;

        public static partial class S
        {
            [Step]
            internal readonly partial record struct Read(int Value)
            {
                private Result<int> Execute() => Ok(Value);
            }

            [Step]
            internal readonly partial record struct Check(int Value)
            {
                private Result<Unit> Execute() => Ok();
            }
        }

        internal static class QueryExtensions
        {
            public static IStep<T> Cast<T>(this IStep<int> source)
                => source.Map(static value => (T)(object)value);
        }

        [Step]
        internal sealed partial record First(bool ChooseFirst)
        {
            private IStep<int> Execute()
                => ChooseFirst
                    ? (from Number value in S.Read(11)
                       where S.Check(value)
                       select value)
                    : (from value in S.Read(22).Map(static value => value)
                       where S.Check(value)
                       select value);
        }

        [Step]
        internal sealed partial record Subsequent(bool ChooseFirst)
        {
            private IStep<int> Execute()
                => ChooseFirst
                    ? (from start in S.Read(10)
                       from Number value in S.Read(start + 1)
                       where S.Check(value)
                       select value)
                    : (from start in S.Read(20)
                       from value in S.Read(start + 2).Map(static value => value)
                       where S.Check(value)
                       select value);
        }
        """;

    [Fact]
    public async Task Analyze_Should_ReportForeignOperations_When_TypedFromUsesAnExtensionCast()
    {
        // arrange
        var test = new CompilationTest(Source);

        // act
        var run = test.Run();
        var issues = await run.AnalyzeAsync();

        // assert
        Assert.Equal(["First", "Subsequent"], run.GeneratorDiagnostics.Select(issue =>
        {
            Assert.Equal("FOAM201", issue.Id);
            Assert.Equal(DiagnosticSeverity.Error, issue.Severity);
            Assert.NotNull(issue.Location.SourceTree);
            return issue.Properties["foam.composition"];
        }));
        Assert.Equal(
            [
                ("FOAM206", "? (from Number value in S.Read(11)", "from"),
                ("FOAM206", "from Number value in S.Read(start + 1)", "from")
            ],
            issues.Except(run.GeneratorDiagnostics).Select(issue =>
            {
                var text = issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken);
                var line = text.Lines.GetLineFromPosition(issue.Location.SourceSpan.Start);
                return (issue.Id, line.ToString().Trim(), text.ToString(issue.Location.SourceSpan));
            }));
        await run.GetSnapshot(diagnostics: issues).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }
}
