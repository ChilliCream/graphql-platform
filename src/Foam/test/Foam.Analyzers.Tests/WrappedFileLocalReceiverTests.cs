using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public class WrappedFileLocalReceiverTests
{
    [Theory]
    [InlineData("s?.Bump() ?? 0")]
    [InlineData("s!.Bump()")]
    [InlineData("(s).Bump()")]
    [InlineData("(s!).Bump()")]
    [InlineData("(s)?.Bump() ?? 0")]
    [InlineData("s?.Bump().GetHashCode() ?? 0")]
    [InlineData("s?.Bump() ?? 0", "int?", "X")]
    public void Generate_Should_ReportAtTheUse_When_AWrappedMapReceiverCallsAFileLocalExtension(
        string expression, string inputType = "string", string leaf = "X.ToString()")
    {
        // arrange
        var declarations = inputType == "int?"
            ? "file static class FX { public static int Bump(this int v) => v + 1; } "
                + "internal static class Extensions { public static int Bump(this int? v) => 0; }"
            : "file static class FX { public static int Bump(this string v) => v.Length; }";
        var test = CreateTest(expression, inputType, leaf, declarations);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Contains("file-local type 'global::FX'", issue.GetMessage());
        Assert.Equal("Bump", issue.Location.SourceTree!.GetText(TestContext.Current.CancellationToken).ToString(issue.Location.SourceSpan));
        Assert.DoesNotContain(run.Output.GetDiagnostics(TestContext.Current.CancellationToken), issue =>
            issue.Severity == DiagnosticSeverity.Error && issue.Location.SourceTree is { } tree && !run.Input.ContainsSyntaxTree(tree));
    }

    [Theory]
    [InlineData("s?.Bump() ?? 0")]
    [InlineData("s!.Bump()")]
    [InlineData("(s).Bump()")]
    [InlineData("(s!).Bump()")]
    [InlineData("(s)?.Bump() ?? 0")]
    [InlineData("s?.Bump().GetHashCode() ?? 0")]
    [InlineData("s?.Bump() ?? 0", "int?", "X")]
    public void Generate_Should_KeepThePlan_When_AWrappedMapReceiverSelectsAnInternalExtension(
        string expression, string inputType = "string", string leaf = "X.ToString()")
    {
        // arrange
        var declarations = inputType == "int?"
            ? "file static class FX { public static int Bump(this int? v) => 0; } "
                + "internal static class Extensions { public static int Bump(this int v) => v + 1; }"
            : "file static class FX { public static int Bump(this string v, string suffix) => v.Length + suffix.Length; } "
                + "internal static class Extensions { public static int Bump(this string v) => v.Length; }";
        var test = CreateTest(expression, inputType, leaf, declarations);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    private static CompilationTest CreateTest(string expression, string inputType, string leaf, string declarations)
        => new($$"""
            using Foam;
            {{declarations}}
            public static partial class S
            {
                [Step] public partial record Tx(int X) { private {{inputType}} Execute() => {{leaf}}; }
            }
            [Step] public partial record Composition
            {
                private IStep<int> Execute() => S.Tx(1).Map(s => {{expression}});
            }
            """);
}
