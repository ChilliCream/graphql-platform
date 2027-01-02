namespace Foam.Analyzers.Tests;

public class PlanRejectionTests
{
    [Fact]
    public void Generate_Should_ReportThePlanRejection_When_AnErrorTypeDiagnosticAlsoApplies()
    {
        // arrange
        const string source = """
            using Foam;
            using static Foam.Flow;
            public record Oops;
            public static partial class S
            {
                [Step] public partial record Seed(int Value) { private int Execute() => Value; }
                [Step] public partial record Read { private Result<int> Execute() => Error(new Oops()); }
            }
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => S.Read().OrElse(failure => failure switch { Oops e => (Result<int>)Error((object)e), _ => failure }).Then(x => S.Seed(x++));
            }
            """;
        var test = new CompilationTest(source);

        // act
        var before = test.Run();
        test.Replace("Steps.cs", source.Replace("Error((object)e)", "Error(e)", StringComparison.Ordinal));
        var edited = test.Run();
        var freshEdited = test.RunFresh();
        test.Replace("Steps.cs", source);
        var restored = test.Run();
        var freshRestored = test.RunFresh();

        // assert
        Assert.Collection(before.GeneratorDiagnostics.OrderBy(issue => issue.Id, StringComparer.Ordinal),
            issue =>
            {
                Assert.Equal("FOAM201", issue.Id);
                Assert.Contains("The expression writes 'x'", issue.GetMessage());
            },
            issue =>
            {
                Assert.Equal("FOAM302", issue.Id);
                Assert.Contains("'Error((object)e)'", issue.GetMessage());
            });
        Assert.Equal("FOAM201", Assert.Single(edited.GeneratorDiagnostics).Id);
        Assert.Equal(Diagnostics(freshEdited), Diagnostics(edited));
        Assert.Equal(Diagnostics(freshRestored), Diagnostics(restored));
        Assert.Equal(Diagnostics(before), Diagnostics(restored));
        Assert.Equal(Sources(freshEdited), Sources(edited));
        Assert.Equal(Sources(freshRestored), Sources(restored));

        static string[] Diagnostics(RunResult run) => run.GeneratorDiagnostics.Select(issue => issue.ToString()).Order(StringComparer.Ordinal).ToArray();
        static string[] Sources(RunResult run) => run.Result.GeneratedSources.Select(source => $"{source.HintName}\n{source.SourceText}").Order(StringComparer.Ordinal).ToArray();
    }
}
