using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class BrokenAuthoredCodeTests
{
    [Theory]
    [InlineData("from q in Steps.Read() let let = stackalloc let[1] select let", "CS1575")]
    [InlineData("Steps.Read().Map(value => (Missing)value)", "CS0246")]
    [InlineData("Steps.Read().Map(value => value +", "CS1525")]
    [InlineData("Steps.Read(); private IStep<int> Execute() => Steps.Read()", "CS0111")]
    public async Task Run_Should_ReturnTheAuthoredErrors_When_TheyAreAllowed(string body, string expectedError)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            [Step] public partial record Read { private int Execute() => 1; }
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => {{body}};
            }
            """);

        // act
        var run = test.Run(allowAuthoredErrors: true);
        var analyzed = await run.AnalyzeAsync();

        // assert
        Assert.Contains(run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Id == expectedError && diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.NotEmpty(run.GetSource("Foam.Leaf.Read"));
        Assert.DoesNotContain(analyzed, diagnostic => diagnostic.Id == "AD0001");
    }
}
