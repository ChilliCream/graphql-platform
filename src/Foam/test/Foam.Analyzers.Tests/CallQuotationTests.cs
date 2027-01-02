using Foam.Analyzers.Helpers;
using Microsoft.CodeAnalysis.CSharp;

namespace Foam.Analyzers.Tests;

public sealed class CallQuotationTests
{
    [Theory]
    [InlineData("\n            Name\n        ", "Name")]
    [InlineData("   Name", "  Name")]
    [InlineData("\n            \"a  b\\n c\"\n        ", "\"a  b\\n c\"")]
    [InlineData("\n            ' ' + Name\n        ", "' ' + Name")]
    [InlineData("\n            $\"a  {Name}   b\"\n        ", "$\"a  {Name}   b\"")]
    [InlineData("\n            \"\"\"a  b\"\"\"\n        ", "\"\"\"a  b\"\"\"")]
    [InlineData("\n            @\"a\n  b\"\n        ", "@\"a b\"")]
    [InlineData("\n            \"\"\"\n            a  b\n            \"\"\"\n        ", "\"\"\" a  b \"\"\"")]
    [InlineData(
        "\n            $$\"\"\"\n            a {{Name}}  b\n            \"\"\"\n        ",
        "$$\"\"\" a {{Name}}  b \"\"\"")]
    [InlineData(" /* omit  this */ Name", "Name")]
    [InlineData("\n            /* omit\n  this */ Name\n        ", "Name")]
    [InlineData(" // omit  this\n            Name\n        ", "Name")]
    [InlineData(
        "\n            Name\n                .Trim()\n                ?.ToUpperInvariant()",
        "Name.Trim()?.ToUpperInvariant()")]
    [InlineData(
        "\n            Format(\n                [\n                    Name\n                    , \"b\"\n                ]\n            )",
        "Format([Name, \"b\"])")]
    [InlineData(
        "\n            Convert(value => value switch\n                {\n                    \"a\" => \"a  b\",\n                    _ => value\n                })",
        "Convert(value => value switch { \"a\" => \"a  b\", _ => value })")]
    public void Generate_Should_QuoteTheCall_When_TheArgumentsContainDifferentKindsOfTrivia(
        string argument,
        string quoted)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace App;

            public sealed class Writable;
            public static partial class Projects
            {
                [Step] public sealed partial record Load(int Project)
                {
                    private int Execute() => Project;
                }

                [Step] public sealed partial record Check([Proves<Writable>] int Project)
                {
                    private void Execute() { }
                }

                public static partial class Write
                {
                    [Step] public sealed partial record Rename([Requires<Writable>] int Project, string? Name)
                    {
                        private int Execute() => Project;
                    }
                }
            }

            [Step] public sealed partial record Run(int Project, string Name)
            {
                private static string Format(string[] names) => string.Join(" ", names);
                private static string Convert(System.Func<string, string> convert) => convert("a");

                private IStep<int> Execute()
                    => from project in Projects.Load(Project)
                       from renamed in Projects.Write.Rename(
                           project,{{argument}})
                       select renamed;
            }
            """);

        // act
        var diagnostic = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM401", diagnostic.Id);
        Assert.Contains($"'Projects.Write.Rename(project, {quoted})'", ReadSingleLine(diagnostic.GetMessage()));
    }

    [Theory]
    [InlineData("\n        \"a  b\"\n    ", "Ok(\"a  b\")")]
    [InlineData("\n#if true\n        \"a  b\"\n#endif\n    ", "Ok( #if true \"a  b\" #endif )")]
    public async Task Analyze_Should_QuoteTheCall_When_AForeignFlowOperationRebindsAnOutcome(
        string argument,
        string quoted)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using Foam;
            namespace App;

            [Step] public sealed partial record Run
            {
                internal static Result<int> Ok(string text) => Foam.Flow.Ok(text.Length);
                private Result<int> Execute() => Ok({{argument}});
            }
            """);

        // act
        var diagnostics = await test.Run().AnalyzeAsync();

        // assert
        var diagnostic = Assert.Single(diagnostics);
        Assert.Contains($"'{quoted}'", ReadSingleLine(diagnostic.GetMessage()));
    }

    [Theory]
    [InlineData("Find(Id)\n    .Then(value => Next(value))", "Find(Id).Then(value => Next(value))")]
    [InlineData("Call(\n    value, )", "Call( value, )")]
    public void Quote_Should_StayOnOneLine_When_AChainOrMalformedCallSpansLines(string source, string expected)
    {
        // arrange
        var expression = SyntaxFactory.ParseExpression(source);

        // act
        var actual = DiagnosticSource.Quote(expression);

        // assert
        Assert.Equal(expected, ReadSingleLine(actual));
    }

    [Fact]
    public void Generate_Should_KeepTheRawFix_When_TheScopeSuggestionQuotesAMultilineLiteral()
    {
        // arrange
        const string call = "G.Save(\n        \"\"\"\n        a  b\n        \"\"\")";
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace App;

            public sealed class Lease;
            public static partial class G
            {
                [Step, Requires<Lease>] public sealed partial record Save(string Name)
                {
                    private int Execute() => Name.Length;
                }

                [Step] public sealed partial record WithLease<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => Provide(Child, new Lease());
                }
            }

            [Step] public sealed partial record Run
            {
                private IStep<int> Execute() => {{call}};
            }
            """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM501", issue.Id);
        Assert.Contains("global::App.G.WithLease(G.Save(\"\"\" a  b \"\"\"))", ReadSingleLine(issue.GetMessage()));
        Assert.Equal($"global::App.G.WithLease({call})", issue.Properties["foam.fix"]);
    }

    private static string ReadSingleLine(string message)
    {
        Assert.DoesNotContain(message, static c => SyntaxFacts.IsNewLine(c));
        return message;
    }
}
