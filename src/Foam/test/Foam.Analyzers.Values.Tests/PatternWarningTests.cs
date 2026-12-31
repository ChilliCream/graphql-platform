using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Foam.Analyzers.Tests;

/// <summary>
/// C# warns about a pattern that always or never matches. The author sees that warning at the pattern and not a second
/// time for the copy in the generated file.
/// </summary>
public sealed class PatternWarningTests
{
    private const string Steps = """
        using Foam;

        namespace Stock;

        public static partial class S
        {
            [Step] public partial record Num(int Id) { private string Execute() => "n" + Id; }
            [Step] public partial record Text(string Value) { private string Execute() => Value + Value.Length; }
        }
        """;

    private const string Composition = """
        using Foam;
        using Stock;
        using static Foam.Flow;
        using static Stock.SExtensions;

        namespace App;

        [Step] public partial record Caller(int Id)
        {
            private const int Limit = 3;
            private IStep<string> Execute() => {BODY};
        }
        """;

    public static TheoryData<string, string, string, bool> Patterns
    {
        get
        {
            var rows = new TheoryData<string, string, string, bool>();
            foreach (var isReferenced in new[] { false, true })
            {
                rows.Add("CS8519", "Limit is 8", "Limit is 8 ? Num(2) : Num(1)", isReferenced);
                rows.Add("CS8519", "Limit is 8", "Num(1).Map(n => Limit is 8 ? \"a\" : n)", isReferenced);
                rows.Add("CS8519", "Limit is 8", "Num(1).Map(n =>\n{\n    return n + (Limit is 8);\n})", isReferenced);
                rows.Add("CS8519", "Limit is 8", "from n in Num(1) let b = Limit is 8 select n + b", isReferenced);
                rows.Add(
                    "CS8519",
                    "Limit is 8",
                    "Id switch { > 1 when Limit is 8 => Num(2), _ => Num(1) }",
                    isReferenced);
                rows.Add("CS8520", "Limit is 3", "Limit is 3 ? Num(2) : Num(1)", isReferenced);
                rows.Add("CS8793", "Limit is not 8", "Limit is not 8 ? Num(2) : Num(1)", isReferenced);
                rows.Add("CS8794", "Id is < 5 or >= 5", "Id is < 5 or >= 5 ? Num(2) : Num(1)", isReferenced);
            }
            return rows;
        }
    }

    [Theory]
    [MemberData(nameof(Patterns))]
    public async Task Analyze_Should_WarnAtTheAuthoredPatternOnly_When_ThePlanCopiesIt(
        string id,
        string pattern,
        string body,
        bool isReferenced)
    {
        // act
        var (run, library) = StepPlacement.Run(Steps, Composition.Replace("{BODY}", body), isReferenced);
        var warnings = await ReadWarningsAsync(run);

        // assert
        var token = TestContext.Current.CancellationToken;
        Assert.Empty(run.GeneratorDiagnostics);
        var warning = Assert.Single(warnings, static item => !item.IsSuppressed);
        Assert.Equal(id, warning.Id);
        Assert.True(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
        Assert.Equal(pattern, warning.Location.SourceTree!.GetText(token).ToString(warning.Location.SourceSpan));
        Assert.Contains(
            warnings,
            item => item.IsSuppressed && item.Id == id && item.Location.GetMappedLineSpan().HasMappedPath);
        foreach (var input in new[] { 0, 2, 5 })
        {
            await AuthoredResult.AssertSameAsync<string>(run.Output, library, "App.Caller", input);
        }
    }

    // Guard: another warning that C# gives for both places stays at both.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_KeepBothWarnings_When_TheyAreNotAboutAPattern(bool isReferenced)
    {
        // act
        var (run, _) = StepPlacement.Run(
            Steps,
            Composition.Replace("{BODY}", "Num(1).Map(n => (n.Length > 9 ? null : n).Trim())"),
            isReferenced);
        var warnings = await ReadWarningsAsync(run);

        // assert
        Assert.Equal(["CS8602", "CS8602"], warnings.Where(static item => !item.IsSuppressed).Select(item => item.Id));
    }

    // Guard: C# has no warning for authored code that it cannot bind, so the one of the copy is the only one.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Analyze_Should_KeepTheWarningOfTheCopy_When_TheAuthoredPatternHasNone(bool isReferenced)
    {
        // act
        var (run, _) = StepPlacement.Run(
            Steps,
            Composition.Replace("{BODY}", "Num(1).Then(n => Id > 1 && Limit is 8 ? Num(n.Length) : Text(n))"),
            isReferenced);
        var warnings = await ReadWarningsAsync(run);

        // assert
        var warning = Assert.Single(warnings, static item => item.Id == "CS8519" && !item.IsSuppressed);
        Assert.False(run.Input.ContainsSyntaxTree(warning.Location.SourceTree));
        Assert.True(warning.Location.GetMappedLineSpan().HasMappedPath);
    }

    private static async Task<ImmutableArray<Diagnostic>> ReadWarningsAsync(RunResult run)
    {
        var options = new CompilationWithAnalyzersOptions(
            new AnalyzerOptions([]),
            onAnalyzerException: null,
            concurrentAnalysis: true,
            logAnalyzerExecutionTime: false,
            reportSuppressedDiagnostics: true);
        var diagnostics = await run
            .Output.WithAnalyzers(FoamAnalyzerSet.All, options)
            .GetAllDiagnosticsAsync(TestContext.Current.CancellationToken);
        return [.. diagnostics.Where(static item => item.Severity >= DiagnosticSeverity.Warning)];
    }
}
