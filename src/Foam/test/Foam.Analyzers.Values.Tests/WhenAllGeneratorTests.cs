using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class WhenAllGeneratorTests
{
    private const string Imports = """
        using System.Threading;
        using Foam;
        using static Foam.Flow;
        namespace Orders;

        """;

    private const string ScopedSteps = """
        public sealed record Transaction;
        public sealed record Lease;
        public static partial class S
        {
            [Step] public readonly partial record struct ReadTransaction
            {
                private int Execute([Scoped] Transaction transaction) => 1;
            }
            [Step] public readonly partial record struct ReadOptional
            {
                private int Execute([Scoped] Transaction? transaction) => transaction is null ? 0 : 1;
            }
            [Step] public readonly partial record struct ReadBoth
            {
                private int Execute([Scoped] Transaction transaction, [Scoped] Lease lease) => 2;
            }
            [Step] public readonly partial record struct ReadLease
            {
                private int Execute([Scoped] Lease lease) => 3;
            }
            [Step] public readonly partial record struct ReadToken
            {
                private bool Execute([Scoped] CancellationToken token) => token.IsCancellationRequested;
            }
            [Step] public readonly partial record struct ThroughTransaction
            {
                private IStep<int> Execute() => ReadTransaction();
            }
            [Step] public readonly partial record struct ThroughOptional
            {
                private IStep<int> Execute() => ReadOptional();
            }
        }
        """;

    private const string ConditionSteps = """
        public sealed record Amount(int Value);
        public sealed record NotPositive;
        public sealed class Positive;
        public static partial class S
        {
            [Step] public sealed partial record Check([Ensures<Positive>] Amount Amount)
            {
                private static bool IsPositive([Proves<Positive>] Amount amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NotPositive());
            }
            [Step] public readonly partial record struct Load(int Number)
            {
                [return: Proves<Positive>]
                private Result<Amount> Execute() => Number > 0 ? Ok(new Amount(Number)) : Error(new NotPositive());
            }
            [Step] public readonly partial record struct Read([Requires<Positive>] Amount Amount)
            {
                private int Execute() => Amount.Value;
            }
            [Step] public readonly partial record struct Observe([Requires<Positive>] Amount Amount)
            {
                private Unit Execute() => default;
            }
            [Step] public readonly partial record struct ReadBoth([Requires<Positive>] Amount First, [Requires<Positive>] Amount Second)
            {
                private int Execute() => First.Value + Second.Value;
            }
        }
        """;

    [Theory]
    [InlineData("ReadTransaction()", "ReadTransaction()")]
    [InlineData("ReadTransaction()", "ThroughTransaction()")]
    [InlineData("ReadOptional()", "ThroughOptional()")]
    public async Task Generate_Should_Warn_When_TwoBranchesNeedTheSameOuterResource(string first, string second)
    {
        // arrange / act
        var run = Compile(ScopedSteps, $"Provide(WhenAll({first}, {second}), new Transaction()).Map((a, b) => a + b)");

        // assert
        var warning = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM512", warning.Id);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Equal("Steps.cs", warning.Location.SourceTree?.FilePath);
        Assert.Contains("Transaction", warning.GetMessage());
        Assert.Contains(first, warning.GetMessage());
        Assert.Contains(second, warning.GetMessage());
        AssertCompiles(run);
    }

    [Fact]
    public async Task Generate_Should_WarnOncePerType_When_MoreThanTwoBranchesShareAResource()
    {
        // arrange / act
        var run = Compile(
            ScopedSteps,
            """
            Provide(Provide(WhenAll(ReadTransaction(), ThroughTransaction(), ReadBoth(), ReadLease()),
                new Transaction()), new Lease()).Map((a, b, c, d) => a + b + c + d)
            """);

        // assert
        var warnings = await run.AnalyzeAsync();
        Assert.Equal(2, warnings.Length);
        Assert.All(warnings, warning => Assert.Equal("FOAM512", warning.Id));
        var transaction = Assert.Single(
            warnings,
            warning => warning.GetMessage().Contains("resource 'Transaction'", StringComparison.Ordinal));
        Assert.Contains("ReadTransaction()", transaction.GetMessage());
        Assert.Contains("ThroughTransaction()", transaction.GetMessage());
        var lease = Assert.Single(
            warnings,
            warning => warning.GetMessage().Contains("resource 'Lease'", StringComparison.Ordinal));
        Assert.Contains("ReadBoth()", lease.GetMessage());
        Assert.Contains("ReadLease()", lease.GetMessage());
        AssertCompiles(run);
    }

    [Theory]
    [InlineData(
        "WhenAll(Provide(ReadTransaction(), new Transaction()), Provide(ThroughTransaction(), new Transaction())).Map((a, b) => a + b)")]
    [InlineData(
        "Provide(WhenAll(Provide(ReadTransaction(), new Transaction()), ThroughTransaction()), new Transaction()).Map((a, b) => a + b)")]
    [InlineData("WhenAll(ReadToken(), ReadToken()).Map((a, b) => a || b ? 1 : 0)")]
    [InlineData(
        "Provide(WhenAll(Provide(WhenAll(ReadTransaction(), Ok(0)), new Transaction()), ReadTransaction()), new Transaction()).Map((a, b) => a.Item1 + b)")]
    public async Task Generate_Should_NotWarn_When_BranchesDoNotShareAReportableResource(string body)
    {
        // arrange / act
        var run = Compile(ScopedSteps, body);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Fact]
    public async Task Generate_Should_WarnAcrossNestedBranches_When_TheSupplyIsOutsideBothGroups()
    {
        var run = Compile(
            ScopedSteps,
            "Provide(WhenAll(WhenAll(ReadTransaction(), Ok(0)), ThroughTransaction()), new Transaction()).Map((a, b) => a.Item1 + b)");

        var warning = Assert.Single(await run.AnalyzeAsync());
        Assert.Equal("FOAM512", warning.Id);
        Assert.Contains("'WhenAll(ReadTransaction(), Ok(0))' and 'ThroughTransaction()'", warning.GetMessage());
        AssertCompiles(run);
    }

    [Fact]
    public async Task Generate_Should_RespectPragma_When_TheGroupUsesASharedResource()
    {
        var run = Compile(
            ScopedSteps,
            "Provide(WhenAll(ReadTransaction(), ThroughTransaction()), new Transaction()).Map((a, b) => a + b)",
            runDirectives: "#pragma warning disable FOAM512");

        Assert.DoesNotContain(await run.AnalyzeAsync(), issue => !issue.IsSuppressed);
        AssertCompiles(run);
        Assert.Contains("RunWhenAllAsync", run.GetSource("Foam.PlanNodes.Orders.Run.0"));
    }

    [Theory]
    [InlineData("?", false)]
    [InlineData("", true)]
    public async Task Generate_Should_SeeOnlyRequiredScopedResources_When_ACalleeIsImported(
        string nullable,
        bool sharesTransaction)
    {
        // arrange
        var producer = new CompilationTest(
            $$"""
            using Foam;
            namespace Remote;
            public sealed record Transaction;
            public static partial class S
            {
                [Step] public readonly partial record struct RemoteRead
                {
                    private int Execute([Scoped] Transaction{{nullable}} transaction) => 1;
                }
            }
            """,
            "Producer").Run();
        producer.AssertValid();
        var consumer = new CompilationTest(
            Imports
                + """
                using Remote;
                using static Orders.SExtensions;
                public static partial class S
                {
                    [Step] public readonly partial record struct LocalRead
                    {
                        private int Execute([Scoped] Remote.Transaction transaction) => 2;
                    }
                }
                [Step] public readonly partial record struct Run
                {
                    private IStep<int> Execute() => Provide(WhenAll(LocalRead(), Remote.S.RemoteRead()),
                        new Remote.Transaction()).Map((a, b) => a + b);
                }
                """,
            reference: producer.EmitReference());

        // act
        var run = consumer.Run();

        // assert
        Assert.Equal(sharesTransaction ? ["FOAM512"] : [], (await run.AnalyzeAsync()).Select(issue => issue.Id));
        AssertCompiles(run);
    }

    [Theory]
    [InlineData("WhenAll(Check(First), Read(First)).Map((_, value) => value)", "Read(First)")]
    [InlineData("WhenAll(Check(First), Check(Second)).Then(_ => ReadBoth(First, Second))", null)]
    [InlineData("WhenAll(Load(1), Load(2)).Then((first, second) => ReadBoth(first, second))", null)]
    [InlineData("WhenAll(Load(1), Ok(1)).Do((first, _) => Observe(first)).Then((first, _) => Read(first))", null)]
    [InlineData("WhenAll(Load(1), Ok(1)).Then(pair => Read(pair.Item1))", "Read(pair.Item1)")]
    [InlineData("WhenAll(Ok(First), Load(1)).Then((first, _) => Read(first))", "Read(first)")]
    public async Task Generate_Should_KeepFactsInTheirBranchUntilTheJoin(string body, string? rejectedRead)
    {
        // arrange / act
        var run = Compile(ConditionSteps, body, "(Amount First, Amount Second)");
        var diagnostics = await run.AnalyzeAsync();

        // assert
        if (rejectedRead is null)
        {
            Assert.Empty(diagnostics);
            run.AssertValid();
        }
        else
        {
            var issue = Assert.Single(diagnostics);
            Assert.Equal("FOAM401", issue.Id);
            Assert.Contains($"'{rejectedRead}' requires", issue.GetMessage());
            Assert.Equal("Steps.cs", issue.Location.GetMappedLineSpan().Path);
        }
    }

    [Theory]
    [InlineData("WhenAll(Ok(1), Ok(\"two\")).Then((int a, string b) => Ok(a + b.Length))")]
    [InlineData(
        "WhenAll(Ok(1), Ok(\"two\"), Ok(true)).Do((a, b, c) => Observe(a, b, c)).Map((a, b, c) => c ? a + b.Length : 0)")]
    [InlineData("WhenAll(Ok(1), Ok(\"two\"), Ok(true), Ok('d')).Map((a, b, c, d) => c ? a + b.Length + d : 0)")]
    [InlineData(
        "WhenAll(WhenAll(Ok(1), Ok(2)), Ok(\"three\")).Then((pair, text) => Ok(pair.Item1 * pair.Item2 + text.Length))")]
    public async Task Generate_Should_CompileTupleOperators_When_WhenAllSuppliesTheirArguments(string body)
    {
        // arrange / act
        var run = Compile(
            """
            public static partial class S
            {
                [Step] public readonly partial record struct Observe(int A, string B, bool C)
                {
                    private Unit Execute() => default;
                }
            }
            """,
            body);

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    [Theory]
    [InlineData("WhenAll(Load(1).Map(amount => amount.Value), Ok(2)).Map((a, b) => a + b)")]
    [InlineData("WhenAll(Load(1), Ok(2)).Then((amount, b) => Ok(amount.Value + b)).Map(x => x * 2)")]
    [InlineData("WhenAll(Load(1), Ok(2)).Map((amount, b) => amount.Value + b).Then(x => Ok(x * 2))")]
    public void Generate_Should_InferLinkedTupleInputsAndOutputs(string body)
    {
        var run = Compile(ConditionSteps, body);

        run.AssertValid();
        Assert.Contains("RunWhenAllAsync", run.GetSource("Foam.PlanNodes.Orders.Run.0"));
    }

    [Theory]
    [InlineData("Ok(1), new Run()")]
    [InlineData("new Run(), Ok(1)")]
    public void Generate_Should_RejectRecursion_When_OnlyOneWhenAllBranchCanSucceed(string branches)
    {
        var run = Compile("", $"WhenAll({branches}).Map((a, b) => a + b)", importsGroup: false);

        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM203", issue.Id);
    }

    [Fact]
    public async Task Generate_Should_EmitNodesAndCompiledSite_When_WhenAllIsMapped()
    {
        // arrange / act
        var run = Compile(
            "",
            "WhenAll(Ok(3), Ok(\"B\")).Map((number, text) => number + text.Length)",
            importsGroup: false);

        // assert
        run.AssertValid();
        var generated = run.GetSource("Foam.PlanNodes.Orders.Run.0");
        Assert.Contains("PlanNode.WhenAll", generated);
        Assert.Contains("RunWhenAllAsync", generated);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_ReportAnAuthoredFileLocalReference_When_AnUnpackedMapCopiesIt()
    {
        // arrange / act
        var run = Compile(
            "file sealed record PrivateValue(int Value);",
            "WhenAll(Ok(1), Ok(2)).Map((a, b) => (object)new PrivateValue(a + b))",
            type: "object",
            importsGroup: false);

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        var token = TestContext.Current.CancellationToken;
        var tree = Assert.Single(run.Input.SyntaxTrees);
        Assert.Same(tree, issue.Location.SourceTree);
        Assert.Equal("PrivateValue", tree.GetText(token).ToString(issue.Location.SourceSpan));
        AssertCompiles(run);
    }

    [Fact]
    public void Generate_Should_KeepBothBranchErrors_When_WholeErrorMappingPassesOneThrough()
    {
        // arrange / act
        var run = Compile(
            """
            public sealed record Missing;
            public sealed record Denied;
            public sealed record Omitted;
            public static partial class S
            {
                [Step] public readonly partial record struct Find(bool Exists)
                {
                    private Result<int> Execute() => Exists ? Ok(1) : Error(new Missing());
                }
                [Step] public readonly partial record struct Read(bool Allowed)
                {
                    private Result<int> Execute() => Allowed ? Ok(2) : Error(new Denied());
                }
            }
            """,
            """
            WhenAll(Find(Exists), Read(Allowed))
                .MapError(error => error switch { Missing => new Omitted(), _ => error })
                .Map((a, b) => a + b)
            """,
            "(bool Exists, bool Allowed)");

        // assert
        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName("Orders.Run+Error");
        Assert.NotNull(error);
        Assert.Equal(
            ["Denied", "Omitted"],
            error.GetUnionCaseFactories().SelectMany(c => c.Parameters).Select(p => p.Type.Name).Order());
    }

    [Theory]
    [InlineData("WhenAll(Now(2).Retry(Once()), Now(3).Retry(Once())).Map((a, b) => a + b)")]
    [InlineData("WhenAll(Later(2).Retry(Once()), Later(3).Retry(Once())).Map((a, b) => a + b)")]
    [InlineData("WhenAll(Now(2).Retry(Once()), Later(3).Retry(Once())).Map(pair => pair.Item1 + pair.Item2)")]
    [InlineData("WhenAll(Now(2).Retry(Once()), Now(3).Retry(Once())).Then((a, b) => Ok(a + b))")]
    [InlineData("from pair in WhenAll(Now(2).Retry(Once()), Now(3).Retry(Once())) select pair.Item1 + pair.Item2")]
    [InlineData(
        "WhenAll(Now(2).Timeout(TimeSpan.FromMinutes(1)), Later(3).Timeout(TimeSpan.FromMinutes(1))).Map((a, b) => a + b)")]
    [InlineData("WhenAll(Now(2).Retry(Once()), Ok(3)).Map((a, b) => a + b)")]
    [InlineData(
        "WhenAll(Now(1).Retry(Once()), Now(2).Retry(Once()), Now(2).Retry(Once())).Map((a, b, c) => a + b + c)")]
    [InlineData(
        "WhenAll(WhenAll(Now(1).Retry(Once()), Now(2).Retry(Once())), Now(2)).Map((pair, c) => pair.Item1 + pair.Item2 + c)")]
    [InlineData("S.Both(Now(5))")]
    public async Task Generate_Should_TypeTheBranchesFromTheirChildren_When_WhenAllCallsWrappers(string body)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            using System;
            using System.Threading.Tasks;
            using Foam;
            using Foam.Resilience;
            using static Foam.Resilience.Schedule;
            using static Foam.Flow;
            using static Policy;
            using static SExtensions;
            public sealed record Busy;
            public static class Policy
            {
                public static RetryOn<Busy> Once() => On<Busy>(Recurs(1));
            }
            public static partial class S
            {
                [Step] public partial record Now(int Value)
                {
                    private Result<int> Execute() => Value > 0 ? Ok(Value) : Error(new Busy());
                }
                [Step] public partial record Later(int Value)
                {
                    private async Task<Result<int>> Execute()
                    {
                        await Task.Yield();
                        return Value > 0 ? Ok(Value) : Error(new Busy());
                    }
                }
                [Step] public partial record Both<T>(IStep<T> Child)
                {
                    private IStep<T> Execute() => from pair in WhenAll(Child.Retry(Once()), Ok(0)) select pair.Item1;
                }
            }
            [Step] public partial record Read { private IStep<int> Execute() => {{body}}; }
            """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        await GenericCompositionTests.AssertRunsAsync(run, 5);
    }

    private static void AssertCompiles(RunResult run)
        => Assert.Empty(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
                .Where(issue => issue.Severity >= DiagnosticSeverity.Warning));

    private static RunResult Compile(
        string declarations,
        string body,
        string inputs = "",
        string type = "int",
        string? runDirectives = null,
        bool importsGroup = true)
        => new CompilationTest(
            $$"""
            {{(importsGroup
                ? Imports.Replace("namespace Orders;", "using static Orders.SExtensions;\nnamespace Orders;", StringComparison.Ordinal)
                : Imports)}}
            {{declarations}}
            {{(runDirectives is null ? "" : runDirectives + "\n")}}[Step] public sealed partial record Run{{inputs}}
            {
                private IStep<{{type}}> Execute() => {{body}};
            }
            """).Run();
}
