using Foam.Analyzers.Analysis;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public sealed class RecursiveWrapperTests
{
    private const string WrapperSource = """
        using Foam;
        using static Foam.Flow;
        namespace Recursion;

        public record E1;
        [Step] public partial record LWF(IStep<int> Child)
        {
            private IStep<int> Execute() => Child.Then(v => v >= 0 ? Ok(v) : Error(new E1()));
        }

        """;

    [Fact]
    public void Link_Should_ReportOnlySpin_When_AWrapperRewalkNeedsLinkedForEachItemFacts()
    {
        // arrange
        var test = new CompilationTest(
            """
            using System.Collections.Generic;
            using Foam;
            using static Foam.Flow;
            using static Recursion.SExtensions;
            namespace Recursion;
            public record E1;
            public sealed record Amount(int Value);
            public sealed record Order(List<Amount> Amounts);
            public sealed class Positive;
            public static partial class S
            {
                [Step] public readonly partial record struct LoadOrder { private Order Execute() => new([new(3)]); }
                [Step] public readonly partial record struct Check<T>([Proves<Positive>] T Amount) { private Unit Execute() => default; }
                [Step] public readonly partial record struct Read<T>([Requires<Positive>] T Amount) { private int Execute() => 1; }
            }
            [Step] public partial record LWF(IStep<int> Child)
            {
                private IStep<int> Execute() => LoadOrder().Then(order =>
                    ForEach(order.Amounts, item => Check<Amount>(item).Then(_ => Read<Amount>(item))))
                    .Then(_ => Child).Then(v => v >= 0 ? Ok(v) : Error(new E1()));
            }
            [Step] public partial record Spin(int D)
            {
                private IStep<int> Execute() => new LWF(new Spin(D + 1));
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.Spin", issue.Properties["foam.step"]);
    }

    [Fact]
    public void Link_Should_ReportOnlySpin_When_TheLocalWrapperCanFailOnlyAfterChildSuccess()
    {
        // arrange: X04T also has a terminating member that can reach the same wrapper error.
        var test = new CompilationTest(
            WrapperSource
                + """
                [Step] public partial record End(int V) { private Result<int> Execute() => Ok(V); }
                [Step] public partial record Spin(int D)
                {
                    private IStep<int> Execute() => new LWF(new Spin(D + 1));
                }
                [Step] public partial record T(int N, int V)
                {
                    private IStep<int> Execute() => N == 0 ? new End(V) : new LWF(new T(N - 1, V));
                }
                """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.Spin", issue.Properties["foam.step"]);
        var terminating = run.Output.GetTypeByMetadataName("Recursion.T")!;
        var union = Assert.Single(terminating.GetTypeMembers("Error"));
        Assert.Contains(union.GetUnionCaseFactories().SelectMany(c => c.Parameters), p => p.Type.Name == "E1");
        Assert.Contains(run.Result.GeneratedSources, source => source.HintName == "Foam.PlanNodes.Recursion.T.0.g.cs");
    }

    [Theory]
    [InlineData(
        """
            [Step] public partial record Spin { private IStep<int> Execute() => new LWF(new Peer()); }
            [Step] public partial record Peer { private IStep<int> Execute() => new Spin(); }
            """,
        "Recursion.Peer",
        "Recursion.Spin")]
    [InlineData(
        """
            [Step] public partial record Outer(IStep<int> Child) { private IStep<int> Execute() => new LWF(Child); }
            [Step] public partial record Spin { private IStep<int> Execute() => new Outer(new Spin()); }
            """,
        "Recursion.Spin")]
    public void Link_Should_ReportEndlessMembers_When_LocalWrappersAddOnlySuccessDependentErrors(
        string source,
        params string[] steps)
    {
        // arrange: mutual recursion and a nested local wrapper, based on X03 and X09.
        var test = new CompilationTest(WrapperSource + source);

        // act
        var diagnostics = test.Run().GeneratorDiagnostics;

        // assert
        Assert.All(diagnostics, issue => Assert.Equal("FOAM203", issue.Id));
        Assert.Equal(steps, diagnostics.Select(issue => issue.Properties["foam.step"]).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Link_Should_ReportOnlyTheWrapperCycle_When_RecoveryCallsAnOrdinaryMember()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Recursion;

            [Step] public partial record W(IStep<int> Child)
            {
                private IStep<int> Execute() => Child.Then(_ => new A());
            }

            [Step] public partial record A
            {
                private IStep<int> Execute() => new W(Ok(1));
            }

            [Step] public partial record Read
            {
                private IStep<int> Execute() => new A().OrElse(error => error switch { _ => Ok(2) });
            }
            """);

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM203", issue.Id);
        Assert.Equal("Recursion.W", issue.Properties["foam.step"]);
    }

    [Theory]
    [InlineData("new One()", 19L)]
    [InlineData("new One().Then(v => v >= 0 ? Ok(v) : Error(new E1()))", 23L)]
    public void Link_Should_UseTheComputedRoundLimit_When_AGroupExchangesErrors(string exit, long expected)
    {
        // arrange: two members, five base facts, and two facts per leaf error.
        // The second row has a further two facts for the Fail operation in A.
        var test = new CompilationTest(
            $$"""
            using Foam;
            using static Foam.Flow;
            namespace Recursion;
            public record E1;
            public record E2;
            [Step] public partial record One { private Result<int> Execute() => Error(new E1()); }
            [Step] public partial record Two { private Result<int> Execute() => Error(new E2()); }
            [Step] public partial record B(int N) { private IStep<int> Execute() => N == 0 ? new Two() : new A(N - 1); }
            [Step] public partial record A(int N) { private IStep<int> Execute() => N <= 0 ? {{exit}} : new B(N - 1); }
            """);
        var seen = new List<long>();
        var previous = StepDependencyGraph.RoundLimitHook.Value;

        // act
        try
        {
            StepDependencyGraph.RoundLimitHook.Value = bound =>
            {
                seen.Add(bound);
                return bound;
            };
            test.Run().AssertValid();
        }
        finally
        {
            StepDependencyGraph.RoundLimitHook.Value = previous;
        }

        // assert: n × F + 1, including a round to detect convergence.
        Assert.Equal(expected, Assert.Single(seen));
    }

    [Fact]
    public void Link_Should_RejectTheWholeGroupAndReportOnce_When_TheRoundLimitIsReached()
    {
        // arrange: A and B exchange different facts and cannot converge in one round.
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Recursion;
            public record E1;
            public record E2;
            [Step] public partial record One { private Result<int> Execute() => Error(new E1()); }
            [Step] public partial record Two { private Result<int> Execute() => Error(new E2()); }
            [Step] public partial record B(int N) { private IStep<int> Execute() => N == 0 ? new Two() : new A(N - 1); }
            [Step] public partial record A(int N) { private IStep<int> Execute() => N == 0 ? new One() : new B(N - 1); }
            """);
        var driver = CSharpGeneratorDriver.Create(
            [new FoamGenerator().AsSourceGenerator()],
            parseOptions: (CSharpParseOptions)test.Compilation.SyntaxTrees.Single().Options,
            driverOptions: new GeneratorDriverOptions(IncrementalGeneratorOutputKind.Implementation));
        var previous = StepDependencyGraph.RoundLimitHook.Value;

        // act
        GeneratorDriver run;
        Compilation output;
        try
        {
            StepDependencyGraph.RoundLimitHook.Value = static _ => 1;
            run = driver.RunGeneratorsAndUpdateCompilation(
                test.Compilation,
                out output,
                out _,
                TestContext.Current.CancellationToken);
        }
        finally
        {
            StepDependencyGraph.RoundLimitHook.Value = previous;
        }

        // assert
        var result = Assert.Single(run.GetRunResult().Results);
        Assert.Null(result.Exception);
        var diagnostic = Assert.Single(result.Diagnostics);
        Assert.Equal("FOAM201", diagnostic.Id);
        Assert.StartsWith(
            "Foam could not finish analysing the recursive steps 'A', 'B'. "
                + "This is a limit of Foam, not an error in this code. Report it with these steps.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
        var record = test
            .Compilation.SyntaxTrees.Single()
            .GetRoot(TestContext.Current.CancellationToken)
            .DescendantNodes()
            .OfType<RecordDeclarationSyntax>()
            .Single(node => node.Identifier.ValueText == "A");
        Assert.Equal(record.Identifier.Span, diagnostic.Location.SourceSpan);
        foreach (var member in new[] { "A", "B" })
        {
            var step = output.GetTypeByMetadataName($"Recursion.{member}")!;
            Assert.DoesNotContain(
                step.GetAttributes(),
                attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
            Assert.DoesNotContain(
                result.GeneratedSources,
                source => source.HintName == $"Foam.PlanNodes.Recursion.{member}.0.g.cs");
        }
    }
}
