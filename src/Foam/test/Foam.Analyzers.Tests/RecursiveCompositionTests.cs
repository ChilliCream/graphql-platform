using System.Collections.Immutable;
using Foam.Analyzers.Analysis;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class RecursiveCompositionTests
{
    private const string Header = """
        using Foam;
        using static Foam.Flow;
        namespace Recursion;

        """;

    [Fact]
    public async Task Link_Should_CompleteBothErrorUnions_When_TwoStepsOnlyFailOrRecurse()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                public record E1;
                public record E2;
                [Step] public partial record FailOne { private Result<int> Execute() => Error(new E1()); }
                [Step] public partial record FailTwo { private Result<int> Execute() => Error(new E2()); }
                [Step] public partial record A(int Depth)
                {
                    private IStep<int> Execute() => Depth == 0 ? Steps.FailOne() : Steps.B(Depth - 1);
                }
                [Step] public partial record B(int Depth)
                {
                    private IStep<int> Execute() => Depth == 0 ? Steps.FailTwo() : Steps.A(Depth - 1);
                }
                """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        foreach (var name in new[] { "A", "B" })
        {
            var step = run.Output.GetTypeByMetadataName($"Recursion.{name}")!;
            var error = Assert.IsType<INamedTypeSymbol>(Assert.Single(step.GetTypeMembers("Error")), exactMatch: false);
            Assert.Equal(
                ["E1", "E2"],
                error
                    .GetUnionCaseFactories()
                    .SelectMany(c => c.Parameters)
                    .Select(p => p.Type.Name)
                    .Order(StringComparer.Ordinal));
        }
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_ConvergeInAConstantNumberOfRounds_When_ErrorsTravelAroundARing(bool reverseNames)
    {
        // arrange
        const int size = 30;
        var declarations = Enumerable
            .Range(0, size)
            .Select(i =>
            {
                var next = Name((i + 1) % size);
                return $$"""
                public record E{{i}};
                [Step] public partial record F{{i}}(int N)
                {
                    private Result<int> Execute() => N == {{i}} ? Error(new E{{i}}()) : Ok(N);
                }
                [Step] public partial record {{Name(i)}}(int N)
                {
                    private IStep<int> Execute() => N <= 0 ? Steps.F{{i}}(N) : Steps.{{next}}(N - 1).Map(n => n + 1);
                }
                """;
            });
        var test = new CompilationTest(Header + string.Join("\n", declarations));
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        var previous = StepDependencyGraph.MemberAnalysisHook.Value;

        // act
        RunResult run;
        try
        {
            StepDependencyGraph.MemberAnalysisHook.Value = member =>
                counts[member.Name] = counts.GetValueOrDefault(member.Name) + 1;
            run = test.Run();
        }
        finally
        {
            StepDependencyGraph.MemberAnalysisHook.Value = previous;
        }

        // assert
        run.AssertValid();
        Assert.Equal(size, counts.Count);
        Assert.InRange(counts.Values.Max(), 1, 4);
        for (var i = 0; i < size; i++)
        {
            var member = run.Output.GetTypeByMetadataName($"Recursion.{Name(i)}")!;
            var union = Assert.Single(member.GetTypeMembers("Error"));
            Assert.Equal(size, union.GetUnionCaseFactories().Count(ctor => ctor.Parameters.Length == 1));
        }

        string Name(int i) => $"R{(reverseNames ? size - 1 - i : i):D2}";
    }

    [Fact]
    public void Link_Should_ReportOnlyTheEndlessStep_When_ASeparateCallerDependsOnIt()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                [Step] public partial record Endless { private IStep<int> Execute() => Steps.Endless(); }
                [Step] public partial record Caller { private IStep<int> Execute() => Steps.Endless(); }
                """);

        // act
        var run = test.Run();
        var diagnostic = Assert.Single(run.GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM203", diagnostic.Id);
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.PlanNodes.Recursion.Caller.0.g.cs");
        Assert.Equal("Endless recursion", diagnostic.Descriptor.Title.ToString());
        Assert.StartsWith(
            "'Recursion.Endless' never returns. Every path calls 'Endless → Endless' again. "
                + "Add a path that returns without the recursive call.",
            diagnostic.GetMessage(),
            StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("Endless", "[Step] public partial record Endless { private IStep<int> Execute() => Steps.Endless(); }")]
    [InlineData(
        "Wrap",
        """
            [Step] public partial record Wrap(IStep<int> Child)
            {
                private IStep<int> Execute() => Steps.Wrap(Child);
            }
            """)]
    public void Link_Should_MarkTheContract_When_TheDeclarationIsRejectedWithFOAM203(string name, string declaration)
    {
        // arrange
        var test = new CompilationTest(Header + declaration);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM203", Assert.Single(run.GeneratorDiagnostics).Id);
        var link = Assert.Single(Assert.Single(run.Result.TrackedSteps["Foam.Link"]).Outputs);
        var analysis = Assert.Single(Assert.IsType<ImmutableArray<PlanAnalysisInfo>>(link.Value));
        Assert.Equal(name, analysis.Output.Contract.Identity.Name);
        Assert.True(analysis.Output.Contract.HasUnreliableErrors);
    }

    [Fact]
    public void Link_Should_KeepOnlyFinalDiagnostics_When_AHandlerBecomesReachableInTheSecondRound()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                public record Missing;
                [Step] public partial record Reject { private Result<int> Execute() => Error(new Missing()); }
                [Step] public partial record A(int Depth)
                {
                    private IStep<int> Execute() => Steps.B(Depth).OrElse(error => error switch { Missing => Ok(42), _ => error });
                }
                [Step] public partial record B(int Depth)
                {
                    private IStep<int> Execute() => Depth == 0 ? Steps.Reject() : Steps.A(Depth - 1);
                }
                """);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        run.AssertValid();
        var generated = Assert.Single(
            run.Result.GeneratedSources,
            source => source.HintName == "Foam.PlanNodes.Recursion.A.0.g.cs");
        Assert.Contains("SourceErrors", generated.SourceText.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public void Link_Should_RefreshBothMembers_When_AnEditBreaksTheCycle()
    {
        // arrange
        const string first = "[Step] public partial record A(int N) { private IStep<int> Execute() => Steps.B(N); }";
        const string second =
            "[Step] public partial record B(int N) { private IStep<int> Execute() => N == 0 ? Ok(N) : Steps.A(N - 1); }";
        var test = new CompilationTest(Header + first);
        test.Add(Header + second, "B.cs");
        var recursive = test.Run();

        // act
        test.Replace(
            "B.cs",
            Header + second.Replace("N == 0 ? Ok(N) : Steps.A(N - 1)", "Ok(N)", StringComparison.Ordinal));
        var acyclic = test.Run();

        // assert
        recursive.AssertValid();
        acyclic.AssertValid();
        Assert.Contains(
            recursive.Result.GeneratedSources,
            source => source.SourceText.ToString().Contains("CallRecursive<", StringComparison.Ordinal));
        Assert.DoesNotContain(
            acyclic.Result.GeneratedSources,
            source => source.SourceText.ToString().Contains("CallRecursive<", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("", "FOAM401")]
    [InlineData("[Ensures<Proof>]", null)]
    public void Link_Should_UseOnlyDeclaredGuarantees_When_ARecursiveCallEstablishesAFact(string guarantee, string? code)
    {
        // arrange
        var test = new CompilationTest(
            Header
                + $$"""
                public record Proof;
                [Step] public partial record Check([Proves<Proof>] int Value) { private int Execute() => Value; }
                [Step] public partial record Read([Requires<Proof>] int Value) { private int Execute() => Value; }
                [Step] public partial record A(int Depth, int Value)
                {
                    private IStep<int> Execute() => Steps.B(Depth, Value).Then(_ => Steps.Read(Value));
                }
                [Step] public partial record B(int Depth, {{guarantee}} int Value)
                {
                    private IStep<int> Execute() => Depth == 0 ? Steps.Check(Value)
                        : Steps.A(Depth - 1, Value).Then(_ => Steps.Check(Value));
                }
                """);

        // act
        var run = test.Run();

        // assert
        if (code is null)
        {
            run.AssertValid();
        }
        else
        {
            Assert.Equal(code, Assert.Single(run.GeneratorDiagnostics).Id);
        }
    }

    [Theory]
    [InlineData("ABCD", false, true)]
    [InlineData("DCBA", false, true)]
    [InlineData("BDAC", true, true)]
    [InlineData("AD", true, false)]
    public void Link_Should_RejectTheMember_When_ARecursiveErrorTypeCannotBeNamed(
        string order,
        bool split,
        bool withService)
    {
        // arrange
        const string leaves = """
            public abstract record Scope { internal sealed record Hidden; }
            public sealed record Service;
            [Step] public partial record ServiceLeaf : Scope
            {
                private Result<int> Execute(Service service) => Ok(1);
            }
            [Step] internal partial record FailureLeaf : Scope
            {
                private Result<int> Execute() => Error(new Hidden());
            }
            """;
        var members = new Dictionary<char, string>
        {
            ['A'] = withService
                ? "[Step] internal partial record A(bool Stop) : Scope { private IStep<int> Execute() => Stop ? Steps.ServiceLeaf() : Steps.C(true); }"
                : "[Step] internal partial record A(bool Stop) : Scope { private IStep<int> Execute() => Stop ? Steps.FailureLeaf() : Steps.D(); }",
            ['B'] = "[Step] internal partial record B : Scope { private IStep<int> Execute() => Steps.D(); }",
            ['C'] =
                "[Step] internal partial record C(bool Stop) : Scope { private IStep<int> Execute() => Stop ? Steps.FailureLeaf() : Steps.B(); }",
            ['D'] = "[Step] public partial record D { private IStep<int> Execute() => Steps.A(false); }"
        };
        var test = new CompilationTest(
            Header + leaves + "\n" + (split ? "" : string.Join("\n", order.Select(name => members[name]))));
        if (split)
        {
            foreach (var name in order)
            {
                test.Add(Header + members[name], $"{name}.cs");
            }
        }

        // act
        var run = test.Run();

        // assert
        var issue = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM222", issue.Id);
        Assert.Equal("Recursion.D", issue.Properties["foam.step"]);
        Assert.Equal(
            "Steps.A(false)",
            Assert
                .Single(run.Input.SyntaxTrees, tree => tree.FilePath == issue.Location.GetLineSpan().Path)
                .GetText(TestContext.Current.CancellationToken)
                .ToString(issue.Location.SourceSpan));
        Assert.DoesNotContain(
            run.Result.GeneratedSources,
            source => source.HintName.StartsWith("Foam.PlanNodes.", StringComparison.Ordinal));
        foreach (var name in order)
        {
            var step = run.Output.GetTypeByMetadataName($"Recursion.{name}")!;
            Assert.DoesNotContain(
                step.GetAttributes(),
                attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        }
    }

    [Fact]
    public void Link_Should_ReportBothEndlessSteps_When_RecursionIsAWrapperChild()
    {
        // arrange
        var test = new CompilationTest(
            "using Foam.Resilience;\n"
                + Header
                + """
                public record Rejected;
                [Step] public partial record Local(IStep<int> Child)
                {
                    private IStep<int> Execute() => Child.Map(value => value + 1);
                }
                [Step] public partial record RetrySpin(int Depth)
                {
                    private IStep<int> Execute() => Steps.RetrySpin(Depth + 1).Retry(Schedule.On<Rejected>(Schedule.Recurs(1)));
                }
                [Step] public partial record LocalSpin(int Depth)
                {
                    private IStep<int> Execute() => Steps.Local(Steps.LocalSpin(Depth + 1));
                }
                [Step] public partial record Caller(int Depth)
                {
                    private IStep<int> Execute() => Steps.RetrySpin(Depth).Then(_ => Steps.LocalSpin(Depth));
                }
                """,
            withResilience: true);

        // act
        var run = test.Run();

        // assert
        var diagnostics = run.GeneratorDiagnostics.OrderBy(issue => issue.Properties["foam.step"]).ToArray();
        Assert.Equal(2, diagnostics.Length);
        foreach (var (issue, name) in diagnostics.Zip(new[] { "LocalSpin", "RetrySpin" }))
        {
            Assert.Equal("FOAM203", issue.Id);
            Assert.StartsWith(
                $"'Recursion.{name}' never returns. Every path calls '{name} → {name}' again. ",
                issue.GetMessage(),
                StringComparison.Ordinal);
        }
        Assert.DoesNotContain(
            run.Output.GetDiagnostics(TestContext.Current.CancellationToken),
            issue => issue.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Link_Should_ShortenThePath_When_AnEndlessCycleHasSevenSteps()
    {
        // arrange
        var declarations = Enumerable
            .Range(0, 7)
            .Select(i =>
                $"[Step] public partial record R{i} {{ private IStep<int> Execute() => Steps.R{(i + 1) % 7}(); }}"
            );
        var test = new CompilationTest(Header + string.Join("\n", declarations));

        // act
        var diagnostics = test.Run().GeneratorDiagnostics;

        // assert
        Assert.Equal(7, diagnostics.Length);
        var first = Assert.Single(diagnostics, issue => issue.Properties["foam.step"] == "Recursion.R0");
        Assert.StartsWith(
            "'Recursion.R0' never returns. Every path calls 'R0 → R1 → R2 → R3 → R4 → R0 and 2 more' again.",
            first.GetMessage(),
            StringComparison.Ordinal);
        Assert.Equal(7, first.AdditionalLocations.Count);
    }

    [Fact]
    public void Link_Should_RejectTheWrapper_When_ItParticipatesInACycle()
    {
        // arrange
        var test = new CompilationTest(
            Header
                + """
                [Step] public partial record W(IStep<int> Child, bool Stop)
                {
                    private IStep<int> Execute() => Stop ? Child : Steps.W(Child, true);
                }
                """);

        // act
        var issue = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM203", issue.Id);
        Assert.StartsWith(
            "Wrapper 'Recursion.W' calls itself. Move the recursion into a step without a child input.",
            issue.GetMessage(),
            StringComparison.Ordinal);
    }
}
