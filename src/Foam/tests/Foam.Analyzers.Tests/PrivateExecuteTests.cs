using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class PrivateExecuteTests
{
    [Theory]
    [InlineData("public", "public", false)]
    [InlineData("public", "public", true)]
    [InlineData("internal", "internal", false)]
    [InlineData("internal", "internal", true)]
    [InlineData("protected internal", "protected internal", false)]
    [InlineData("protected internal", "protected internal", true)]
    [InlineData("internal protected", "protected internal", false)]
    [InlineData("private protected", "private protected", true)]
    [InlineData("protected", "protected", false)]
    [InlineData("private", null, false)]
    [InlineData("private", null, true)]
    [InlineData("", null, false)]
    [InlineData("", null, true)]
    public async Task Execute_Should_RequirePrivateAccessibility(
        string modifiers,
        string? accessibility,
        bool composition)
    {
        var declaration = composition ? "IStep<int> Execute() => Steps.Load();" : "int Execute() => 1;";
        var source = $$"""
            using Foam;

            [Step] partial record Load
            {
                private int Execute() => 1;
            }

            [Step] partial record Read
            {
                {{(modifiers.Length == 0 ? "" : modifiers + " ")}}{{declaration}}
            }

            partial record NotAStep
            {
                public int Execute() => 1;
            }
            """;
        var run = new CompilationTest(source).Run();
        run.AssertValid();

        var diagnostics = await run.AnalyzeAsync();

        if (accessibility is null)
        {
            Assert.Empty(diagnostics);
            return;
        }

        var diagnostic = Assert.Single(diagnostics);
        Assert.Equal("FOAM209", diagnostic.Id);
        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Equal(
            modifiers.Split(' ')[0],
            source[diagnostic.Location.SourceSpan.Start..diagnostic.Location.SourceSpan.End]);
        Assert.StartsWith(
            $"'Read.Execute' is not private. It is declared '{accessibility}'. Declare it 'private'.",
            diagnostic.GetMessage());
    }
}
