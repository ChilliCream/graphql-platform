using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

/// <summary>
/// Generated code writes the item type of a loop, also when only the linked plan knows it.
/// </summary>
public sealed class ForEachItemTypeTests
{
    private const string Steps = """
        using System;
        using System.Collections.Generic;
        using System.Linq;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        using static SExtensions;
        public static class Values
        {
            public static T[] Twice<T>(T value) => [value, value];
            public static (T, U)[] Pair<T, U>(T first, U second) => [(first, second)];
        }
        file sealed record Local(int Value);
        public static partial class S
        {
            [Step] public partial record Later(int Value)
            {
                private async Task<int> Execute()
                {
                    await Task.Yield();
                    return Value;
                }
            }
        }

        """;

    public static MatrixTheoryData<string, string> LinkedSources
        => new(
            [
                "Enumerable.Repeat(a, 2), i => Later(i)",
                "Enumerable.Repeat(a, 2), i => Ok(i)",
                "Enumerable.Repeat(a, 2), i => Later(0).Map(z => z + i)",
                "Values.Twice(a), i => Later(i)",
                "Values.Pair(\"text\", (a, 1)), i => Later(i.Item2.Item1)",
                "new[] { (a, 1) }, i => Later(i.a)",
                "new[] { (1, (a, a)) }, i => Later(i.Item2.Item2)",
                "new[] { 1, 2 }.Select(x => (x, a)), i => Later(i.a)",
                "from x in new[] { 1, 2 } select (x, a), i => Later(i.a)",
                "Enumerable.Range(1, 2).Zip(new[] { a }), i => Later(i.Second)",
                "new[] { new[] { a } }, i => Later(i[0])"
            ],
            [
                "Later(3).Then(a => {loop}({body})).Map(items => items[0])",
                "from a in Later(3) from items in {loop}({body}) select items[0]"
            ]);

    [Theory]
    [MemberData(nameof(LinkedSources))]
    public async Task Generate_Should_WriteTheItemType_When_TheSourceReadsAnEarlierValue(string body, string place)
    {
        // arrange
        var test = Read(
            place
                .Replace("{loop}", "ForEach", StringComparison.Ordinal)
                .Replace("{body}", body, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 3);
    }

    [Theory]
    [InlineData("ForEach", "new[] { new { A = 1 } }", "Later(i.A)")]
    [InlineData("ForEach", "new[] { new { A = 1 } }", "Ok(i)")]
    [InlineData("ForEach", "new[] { new { A = 1 } }", "Later(1).Map(z => z + i.A)")]
    [InlineData("ForEach", "new[] { new { a } }", "Later(i.a)")]
    [InlineData("ForEach", "new[] { 1, 2 }.Select(x => new { x })", "Later(i.x)")]
    [InlineData("ForEach", "new[] { 1, 2 }.Select(x => new { x, a })", "Later(i.a)")]
    [InlineData("ForEach", "Enumerable.Repeat(new { a }, 2)", "Ok(i.a)")]
    [InlineData("ForEach", "new[] { (new { a }, 1) }", "Later(i.Item2)")]
    [InlineData("ParallelForEach", "new[] { new { A = a } }", "Later(i.A)")]
    public void Generate_Should_ReportTheSource_When_TheItemsHaveAnAnonymousType(
        string loop,
        string source,
        string body)
    {
        // arrange
        var test = Read($"Later(3).Then(a => {loop}({source}, i => {body})).Map(items => items.Length)");

        // act
        var run = test.Run();

        // assert
        AssertReports(run, source);
    }

    [Theory]
    [InlineData("new[] { new Local(1) }")]
    [InlineData("new[] { new Local(a) }")]
    [InlineData("new[] { 1, 2 }.Select(x => new Local(x + a))")]
    [InlineData("Enumerable.Repeat(new Local(a), 2)")]
    public void Generate_Should_ReportTheType_When_TheItemsHaveAFileLocalType(string source)
    {
        // arrange
        var test = Read($"Later(3).Then(a => ForEach({source}, i => Later(i.Value))).Map(items => items.Length)");

        // act
        var run = test.Run();

        // assert
        AssertReports(run, "Local");
    }

    private static void AssertReports(RunResult run, string location)
    {
        var token = TestContext.Current.CancellationToken;
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal(location, issue.Location.SourceTree!.GetText(token).ToString(issue.Location.SourceSpan));
        Assert.Empty(
            run.Output.GetDiagnostics(token)
                .Where(static diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static CompilationTest Read(string body)
        => new(
            Steps
                + $$"""
                [Step] public partial record Read
                {
                    private IStep<int> Execute() => {{body}};
                }
                """);
}
