using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ParallelForEachDiagnosticTests
{
    private const string Imports = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using System.Threading;
        using System.Threading.Tasks;
        using Foam;
        using static Foam.Flow;
        namespace Stock;

        """;

    private const string ScopedSteps = """
        public sealed class Transaction;
        public sealed class Lease;
        public static partial class S
        {
            [Step] public readonly partial record struct Reserve(int Line)
            {
                private async ValueTask<int> Execute([Scoped] Transaction transaction, [Scoped] Lease? lease)
                {
                    await Task.Yield();
                    return Line;
                }
            }
            [Step] public readonly partial record struct ReserveThrough(int Line)
            {
                private IStep<int> Execute() => Reserve(Line);
            }
            [Step] public readonly partial record struct ReadToken(int Line)
            {
                private async ValueTask<int> Execute([Scoped] CancellationToken token)
                {
                    await Task.Yield();
                    return token.IsCancellationRequested ? 0 : Line;
                }
            }
            [Step] public readonly partial record struct ReadTransaction(int Line)
            {
                private async ValueTask<int> Execute([Scoped] Transaction transaction)
                {
                    await Task.Yield();
                    return Line;
                }
            }
            [Step] public readonly partial record struct Begin
            {
                private async ValueTask<Transaction> Execute()
                {
                    await Task.Yield();
                    return new Transaction();
                }
            }
            [Step] public readonly partial record struct Release(Transaction Transaction)
            {
                private Unit Execute() => default;
            }
            [Step] public sealed partial record InTransaction<T>(IStep<T> Work)
            {
                private IStep<T> Execute()
                    => Using(S.Begin(), transaction => Provide(Work, transaction), transaction => Release(transaction));
            }
        }
        public sealed record Order(int[] Lines);
        public static partial class S
        {
            [Step] public readonly partial record struct LoadOrder
            {
                private Order Execute() => new([1]);
            }
        }
        """;

    private const string PriceSteps = """
        public sealed class Transaction;
        public static partial class S
        {
            [Step] public readonly partial record struct GetPrice(int Line)
            {
                private int Execute() => Line * 10;
            }
            [Step] public readonly partial record struct GetPriceThrough(int Line)
            {
                private IStep<int> Execute() => GetPrice(Line).Then(price => GetPrice(price));
            }
            [Step] public readonly partial record struct ReadTransaction(int Line)
            {
                private int Execute([Scoped] Transaction transaction) => Line;
            }
            [Step] public readonly partial record struct FetchPrice(int Line)
            {
                private async ValueTask<int> Execute()
                {
                    await Task.Yield();
                    return Line;
                }
            }
            [Step] public readonly partial record struct FetchPriceThrough(int Line)
            {
                private IStep<int> Execute() => GetPrice(Line).Then(price => FetchPrice(price));
            }
            [Step] public sealed partial record Countdown(int Depth)
            {
                private IStep<int> Execute() => Depth <= 0 ? Ok(0) : Countdown(Depth - 1);
            }
        }
        public sealed record Order(int[] Lines);
        public static partial class S
        {
            [Step] public readonly partial record struct LoadOrder
            {
                private Order Execute() => new([1]);
            }
        }
        """;

    [Theory]
    [InlineData("ParallelForEach(Lines, line => Reserve(line))")]
    [InlineData("ParallelForEach(Lines, line => ReserveThrough(line))")]
    [InlineData("ParallelForEach(Lines, line => Reserve(line), maxDegreeOfParallelism: 1)")]
    [InlineData("LoadOrder().Then(order => ParallelForEach(order.Lines, line => Reserve(line)))")]
    [InlineData("from order in LoadOrder() from all in ParallelForEach(order.Lines, line => Reserve(line)) select all")]
    public async Task Generate_Should_WarnOncePerType_When_ItemsNeedAResourceFromOutsideTheLoop(string body)
    {
        // arrange
        var test = new CompilationTest(
            Source(ScopedSteps, $"Provide(Provide({body}, new Transaction()), new Lease())", "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var warnings = await run.AnalyzeAsync();

        // assert
        Assert.Equal(["FOAM512", "FOAM512"], warnings.Select(warning => warning.Id));
        Assert.All(warnings, warning => Assert.Equal(DiagnosticSeverity.Warning, warning.Severity));
        Assert.All(warnings, warning => Assert.Equal("Steps.cs", warning.Location.SourceTree?.FilePath));
        Assert.Single(
            warnings,
            warning => warning.GetMessage().Contains("resource 'Transaction'", StringComparison.Ordinal));
        Assert.Single(warnings, warning => warning.GetMessage().Contains("resource 'Lease'", StringComparison.Ordinal));
        AssertCompiles(run);
    }

    [Fact]
    public async Task Generate_Should_NameTheLoopAndItsRepair_When_ItemsShareAResource()
    {
        // arrange
        var test = new CompilationTest(
            Source(ScopedSteps, "ParallelForEach(Lines, line => ReadTransaction(line))", "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal(
            "Several items of 'ParallelForEach(Lines, ...)' use scoped resource 'Transaction' at the same time. "
                + "ParallelForEach overlaps its items, and 'Transaction' is supplied outside of the loop. "
                + "Use 'ForEach' to run the items one after the other, or supply a separate 'Transaction' inside the body. "
                + "Suppress the warning if 'Transaction' allows concurrent use."
                + DiagnosticMessages.Docs("FOAM512"),
            warning.GetMessage());
        Assert.Equal("Stock.Run", warning.Properties["foam.step"]);
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Equal(
            "ParallelForEach(Lines, line => ReadTransaction(line))",
            tree.GetText(TestContext.Current.CancellationToken).ToString(warning.Location.SourceSpan));
    }

    [Theory]
    [InlineData("ParallelForEach(Lines, line => ReadToken(line))")]
    [InlineData("ParallelForEach(Lines, line => Provide(Provide(Reserve(line), new Transaction()), new Lease()))")]
    [InlineData("ParallelForEach(Lines, line => InTransaction(ReadTransaction(line)))")]
    [InlineData("ForEach(Lines, line => ReadTransaction(line))")]
    public async Task Generate_Should_NotWarn_When_ItemsShareNoReportableResource(string body)
    {
        // arrange
        var test = new CompilationTest(Source(ScopedSteps, body, "ImmutableArray<int>"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_WarnForTheLoopOnly_When_ItRunsInAWhenAllBranch()
    {
        // arrange
        var test = new CompilationTest(
            Source(
                ScopedSteps,
                "Provide(WhenAll(ParallelForEach(Lines, line => ReadTransaction(line)), Ok(0)), new Transaction()).Map((all, _) => all)",
                "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM512", warning.Id);
        Assert.StartsWith("Several items of 'ParallelForEach(Lines, ...)'", warning.GetMessage());
    }

    [Theory]
    [InlineData(PriceSteps, "GetPrice(line), GetPrice(line)", "FOAM226")]
    [InlineData(PriceSteps, "ReadTransaction(line), ReadTransaction(line)", "FOAM226")]
    [InlineData(PriceSteps, "GetPrice(line), FetchPrice(line)", null)]
    [InlineData(PriceSteps, "FetchPrice(line), FetchPrice(line)", null)]
    [InlineData(ScopedSteps, "ReadTransaction(line), ReadTransaction(line)", "FOAM512")]
    public async Task Generate_Should_ReportAtMostOneLoopWarning_When_TheBodyIsAValidateGroup(
        string steps,
        string branches,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Source(
                steps,
                $"ParallelForEach(Lines, line => Validate({branches}).Map((left, right) => left + right))",
                "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var warnings = await run.AnalyzeAsync();

        // assert
        AssertLoopWarning(expected, warnings);
        AssertCompiles(run);
    }

    [Theory]
    [InlineData(PriceSteps, "GetPrice(line)", "GetPrice(1)", "FOAM226")]
    [InlineData(PriceSteps, "ReadTransaction(line)", "ReadTransaction(1)", "FOAM226")]
    [InlineData(PriceSteps, "FetchPrice(line)", "GetPrice(1)", null)]
    [InlineData(PriceSteps, "FetchPrice(line)", "FetchPrice(1)", null)]
    [InlineData(ScopedSteps, "ReadTransaction(line)", "ReadTransaction(1)", "FOAM512")]
    public async Task Generate_Should_ReportAtMostOneLoopWarning_When_TheLoopIsAValidateBranch(
        string steps,
        string body,
        string sibling,
        string? expected)
    {
        // arrange
        var test = new CompilationTest(
            Source(
                steps,
                $"Validate(ParallelForEach(Lines, line => {body}), {sibling}).Map((all, one) => all.Length + one)",
                "int"));

        // act
        var run = test.Run();
        var warnings = await run.AnalyzeAsync();

        // assert
        AssertLoopWarning(expected, warnings);
        AssertCompiles(run);
    }

    [Theory]
    [InlineData("GetPrice(line)", "GetPrice(line)")]
    [InlineData("Ok(line)", "Ok(line)")]
    [InlineData("GetPriceThrough(line)", "GetPriceThrough(line)")]
    [InlineData("GetPrice(line).Then(price => GetPrice(price))", "GetPrice(line).Then(price => GetPrice(price))")]
    [InlineData("ReadTransaction(line)", "ReadTransaction(line)")]
    public async Task Generate_Should_WarnOnlyAboutTheMissingOverlap_When_TheBodyNeverSuspends(
        string body,
        string named)
    {
        // arrange
        var test = new CompilationTest(
            Source(PriceSteps, $"ParallelForEach(Lines, line => {body})", "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM226", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal(
            "'ParallelForEach(Lines, ...)' in 'Stock.Run' runs one item at a time. "
                + $"'{named}' never suspends, and ParallelForEach does not use extra threads. "
                + "Use 'ForEach', or make the step asynchronous if it does I/O."
                + DiagnosticMessages.Docs("FOAM226"),
            warning.GetMessage());
        Assert.Equal("Stock.Run", warning.Properties["foam.step"]);
        AssertCompiles(run);
    }

    [Theory]
    [InlineData("LoadOrder().Then(order => ParallelForEach(order.Lines, line => GetPrice(line)))")]
    [InlineData(
        "from order in LoadOrder() from all in ParallelForEach(order.Lines, line => GetPrice(line)) select all")]
    public async Task Generate_Should_WarnAboutTheMissingOverlap_When_TheItemTypeIsLinked(string body)
    {
        // arrange
        var test = new CompilationTest(Source(PriceSteps, body, "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM226", warning.Id);
        Assert.StartsWith("'ParallelForEach(order.Lines, ...)'", warning.GetMessage());
    }

    [Theory]
    [InlineData("FetchPrice(line)")]
    [InlineData("FetchPriceThrough(line)")]
    [InlineData("Countdown(line)")]
    public async Task Generate_Should_NotWarn_When_TheBodyMaySuspend(string body)
    {
        // arrange
        var test = new CompilationTest(
            Source(PriceSteps, $"ParallelForEach(Lines, line => {body})", "ImmutableArray<int>"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_NotWarn_When_TheStepOfTheBodyIsRecursive()
    {
        // arrange
        var test = new CompilationTest(
            Source(
                """
                public static partial class S
                {
                    [Step] public sealed partial record Price(int Depth, int[] Children)
                    {
                        private IStep<int> Execute()
                            => ParallelForEach(Children, child => Price(Depth - 1, Children))
                                .Map(prices => prices.Sum());
                    }
                }
                """,
                "Price(2, Lines)",
                "int"));

        // act
        var run = test.Run();

        // assert
        Assert.DoesNotContain(await run.AnalyzeAsync(), issue => issue.Id is "FOAM226" or "FOAM512");
    }

    [Fact]
    public async Task Generate_Should_NotWarn_When_TheStepOfTheBodyIsImported()
    {
        // arrange
        var producer = new CompilationTest(
            """
            using Foam;
            namespace Remote;
            public static partial class S
            {
                [Step] public readonly partial record struct RemotePrice(int Line)
                {
                    private int Execute() => Line;
                }
            }
            """,
            "Producer").Run();
        producer.AssertValid();
        var test = new CompilationTest(
            "using Remote;\n"
                + Source("", "ParallelForEach(Lines, line => Remote.S.RemotePrice(line))", "ImmutableArray<int>"),
            reference: producer.EmitReference());

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("FOAM226", PriceSteps, "ParallelForEach(Lines, line => GetPrice(line))")]
    [InlineData("FOAM512", ScopedSteps, "ParallelForEach(Lines, line => ReadTransaction(line))")]
    public async Task Generate_Should_RespectPragma_When_TheLoopWarningIsDisabled(string id, string steps, string body)
    {
        // arrange
        var test = new CompilationTest(Source(steps, body, "ImmutableArray<int>", $"#pragma warning disable {id}"));

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.DoesNotContain(diagnostics, issue => !issue.IsSuppressed);
        AssertCompiles(run);
    }

    [Theory]
    [InlineData("maxDegreeOfParallelism: 0", "0", "0")]
    [InlineData("-2", "-2", "-2")]
    [InlineData("None", "None", "0")]
    [InlineData("default", "default", "0")]
    public async Task Analyze_Should_Reject_When_TheConstantLimitIsNeitherPositiveNorMinusOne(
        string argument,
        string authored,
        string value)
    {
        // arrange
        var test = new CompilationTest(
            Source(
                PriceSteps + "\npublic static class Limits { public const int None = 0; }",
                $"ParallelForEach(Lines, line => FetchPrice(line), {argument.Replace("None", "Limits.None")})",
                "ImmutableArray<int>"));

        // act
        var run = test.Run();
        var error = Assert.Single(await run.AnalyzeAsync());

        // assert
        run.AssertValid();
        Assert.Equal("FOAM227", error.Id);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Equal(
            "'ParallelForEach(Lines, ...)' in 'Stock.Run' cannot run with "
                + $"'maxDegreeOfParallelism: {value}'. The value is neither positive nor -1. "
                + "Use a positive number, or omit the argument for 'Environment.ProcessorCount'."
                + DiagnosticMessages.Docs("FOAM227"),
            error.GetMessage());
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.EndsWith(
            authored.Replace("None", "Limits.None"),
            tree.GetText(TestContext.Current.CancellationToken).ToString(error.Location.SourceSpan));
    }

    [Theory]
    [InlineData("ParallelForEach(Lines, line => FetchPrice(line))")]
    [InlineData("ParallelForEach(Lines, line => FetchPrice(line), -1)")]
    [InlineData("ParallelForEach(Lines, line => FetchPrice(line), maxDegreeOfParallelism: 1)")]
    [InlineData("ParallelForEach(Lines, line => FetchPrice(line), Width)")]
    public async Task Analyze_Should_Accept_When_TheLimitIsValidOrKnownOnlyAtRunTime(string body)
    {
        // arrange
        var test = new CompilationTest(Source(PriceSteps, body, "ImmutableArray<int>"));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("WhenAll(Lines.Select(line => FetchPrice(line)))", "ParallelForEach(Lines, ...)")]
    [InlineData(
        "LoadOrder().Then(order => WhenAll(order.Lines.Select(line => FetchPrice(line))))",
        "ParallelForEach(order.Lines, ...)")]
    [InlineData("Ok(Lines.Select(line => FetchPrice(line)))", "ForEach(Lines, ...)")]
    public async Task Analyze_Should_NameTheLoopThatFits_When_SelectReturnsSteps(string body, string loop)
    {
        // arrange
        var test = new CompilationTest(Source(PriceSteps, body, "object"));

        // act
        var run = test.Run();
        var warning = Assert.Single(await run.AnalyzeAsync(), issue => issue.Id == "FOAM220");

        // assert
        Assert.Contains($"Use '{loop}' to run ", warning.GetMessage());
    }

    // The other steps of the group cannot fail either, so FOAM312 reports the group next to the loop.
    private static void AssertLoopWarning(string? expected, Diagnostic[] warnings)
    {
        Assert.Single(warnings, static warning => warning.Id == "FOAM312");
        var loop = warnings.Where(static warning => warning.Id != "FOAM312").ToArray();
        Assert.Equal(expected is null ? [] : [expected], loop.Select(static warning => warning.Id));
        Assert.All(loop, static warning => Assert.Contains("'ParallelForEach(Lines, ...)'", warning.GetMessage()));
    }

    private static void AssertCompiles(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity >= DiagnosticSeverity.Warning));

    private static string Source(string declarations, string body, string type, string? runDirectives = null)
        => $$"""
            {{Imports}}
            {{(declarations.Length == 0 ? "" : "using static Stock.SExtensions;")}}
            {{declarations}}
            {{(
                runDirectives is null
                    ? ""
                    : runDirectives + "\n")}}[Step] public sealed partial record Run(int[] Lines, int Width)
            {
                private IStep<{{type}}> Execute() => {{body}};
            }
            """;
}
