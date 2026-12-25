namespace Foam.Analyzers.Tests;

/// <summary>
/// In this broken code <c>let</c> is a keyword and not a name, so the query declares several range variables without a
/// name. Roslyn looks up variables that share a name in an order that changes with each compilation.
/// </summary>
public sealed class RepeatedVariableNameTests
{
    [Theory]
    [InlineData("let += 1", "FOAM217")]
    [InlineData("ref let", "FOAM201")]
    [InlineData("stackalloc let[1]", "FOAM201")]
    public void Generate_Should_GiveTheSameOutput_When_VariablesShareAName(string value, string id)
    {
        // arrange
        var source =
            $$"""
            using Foam;
            [Step] public partial record Read { private int Execute() => 1; }
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => from q in Steps.Read() let let = {{value}} select let;
            }
            """;

        // act
        var outputs = Enumerable.Range(0, 100).Select(_ => Generate(source)).Distinct().ToArray();

        // assert
        Assert.Contains(id, Assert.Single(outputs), StringComparison.Ordinal);
    }

    private static string Generate(string source)
    {
        var run = new CompilationTest(source).Run();
        return string.Join(
            "\n",
            [
                .. run.GeneratorDiagnostics.Select(static diagnostic => diagnostic.ToString()),
                .. run.Result.GeneratedSources.Select(static file => file.HintName + "\n" + file.SourceText)
            ]);
    }
}
