using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ForEachGeneratorTests
{
    private const string Orders = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using System.Linq;
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;
        namespace Stock;

        public sealed record Order(List<int> Lines);
        public sealed record OutOfStock(int Item);
        public static partial class S
        {
            [Step] public readonly partial record struct LoadOrder
            {
                private Order Execute() => new([1, 2]);
            }
            [Step] public readonly partial record struct Reserve(int Item)
            {
                private Result<int> Execute() => Item == 1 ? Ok(Item) : Error(new OutOfStock(Item));
            }
        }
        [Step] public readonly partial record struct ReserveOrder
        {
            private IStep<ImmutableArray<int>> Execute() => LoadOrder().Then(order =>
                ForEach(order.Lines.Where(line => line > 0), line => Reserve(line)));
        }
        """;

    [Theory]
    [InlineData("Lines!", true, false)]
    [InlineData("Lines", true, true)] // Guard: keep only the authored warning.
    [InlineData("Lines", false, false)] // Guard: disabling warnings does not introduce a generated warning.
    [InlineData("Lines!", false, false)]
    public void Generate_Should_PreserveSourceNullability_When_TheSourceIsNullable(
        string source,
        bool warnings,
        bool hasWarning)
    {
        // arrange
        var test = new CompilationTest(
            $$"""
            #nullable {{(warnings ? "enable" : "disable warnings")}}
            using System.Collections.Immutable;
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;
            public static partial class S
            {
                [Step] public readonly partial record struct Double(int Item)
                {
                    private int Execute() => Item * 2;
                }
            }
            [Step] public readonly partial record struct Collect(int[]? Lines)
            {
                private IStep<ImmutableArray<int>> Execute() => ForEach({{source}}, item => Double(item));
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        var diagnostics = run
            .Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(static item => item.Severity is DiagnosticSeverity.Error or DiagnosticSeverity.Warning)
            .ToArray();
        if (hasWarning)
        {
            var warning = Assert.Single(diagnostics);
            Assert.Equal("CS8604", warning.Id);
            Assert.Equal("Steps.cs", warning.Location.SourceTree?.FilePath);
        }
        else
        {
            Assert.Empty(diagnostics);
        }
    }

    [Fact]
    public async Task Generate_Should_IncludeTheBodyError_When_AForEachUsesALinkedSource()
    {
        // arrange
        var test = new CompilationTest(Orders);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName("Stock.ReserveOrder+Error");
        Assert.NotNull(error);
        Assert.Contains(error.GetUnionCaseFactories(), ctor => ctor.Parameters is [{ Type.Name: "OutOfStock" }]);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_ReuseTheSemanticRead_When_AnUnrelatedFileIsEdited()
    {
        // arrange
        var test = new CompilationTest(Orders);
        test.Add("class Other { int Value() => 1; }", "Other.cs");
        test.Run().AssertValid();

        // act
        test.Replace("Other.cs", "class Other { int Value() => 2; }");
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Equal(1, run.Count("Foam.Analyze.Root", IncrementalStepRunReason.Cached));
        Assert.Equal(1, run.Count("Foam.Root.PlanNodeSemantics", IncrementalStepRunReason.Cached));
        Assert.Equal(1, run.Count("Foam.Root.PlanNodeDraft", IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void Generate_Should_BindAnEnumerableSource_When_ItReadsAQueryVariable()
    {
        // arrange
        var source = Orders.Replace(
            "LoadOrder().Then(order =>\n        ForEach(order.Lines.Where(line => line > 0), line => Reserve(line)))",
            """
            from order in LoadOrder()
            from reserved in ForEach(order.Lines, line => Reserve(line))
            select reserved
            """,
            StringComparison.Ordinal);
        Assert.NotEqual(Orders, source);
        var test = new CompilationTest(source);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("ForEach(Amounts, amount => Check(amount).Then(_ => Read(amount)))")]
    [InlineData("ForEach(Amounts, (Amount amount) => Check(amount).Then(_ => Read(amount)))")]
    [InlineData("ForEach<Amount, int>(Amounts, amount => Check(amount).Then(_ => Read(amount)))")]
    [InlineData(
        "LoadOrder().Then(order => ForEach(order.Amounts, (Amount amount) => Check(amount).Then(_ => Read(amount))))")]
    public void Generate_Should_AcceptTheRead_When_TheSameTypedItemIsChecked(string expression)
    {
        // arrange
        var test = new CompilationTest(ItemFacts(expression));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        run.AssertValid();
    }

    // Guard: having a static type does not itself discharge a condition.
    [Theory]
    [InlineData("ForEach(Amounts, amount => Read(amount))")]
    [InlineData("ForEach(Amounts, amount => Check(Other).Then(_ => Read(amount)))")]
    public void Generate_Should_RejectTheRead_When_TheItemWasNotChecked(string expression)
    {
        // arrange
        var test = new CompilationTest(ItemFacts(expression));

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_RejectTheRead_When_TheLoopBodyAloneEstablishesTheFact()
    {
        // arrange
        var test = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;
            public sealed record Amount(int Value);
            public sealed class Positive;
            public static partial class S
            {
                [Step] public sealed partial record Check([Ensures<Positive>] Amount Amount)
                {
                    private static bool IsPositive([Proves<Positive>] Amount amount) => amount.Value > 0;

                    private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error("negative");
                }
                [Step] public readonly partial record struct Read([Requires<Positive>] Amount Amount)
                {
                    private int Execute() => Amount.Value;
                }
            }
            [Step] public readonly partial record struct ReadAfterLoop(int[] Lines, Amount Amount)
            {
                private IStep<int> Execute() => ForEach(Lines, _ => Check(Amount)).Then(_ => Read(Amount));
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_SuggestAnExplicitItemType_When_TheSourceTypeIsUnknown()
    {
        // arrange
        var test = new CompilationTest(
            Orders.Replace("order.Lines.Where(line => line > 0)", "order.Missing", StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", error.Id);
        Assert.Contains("Write the item type: '(Line line) => ...'.", error.GetMessage());
    }

    // Guard: the child must run exactly once, even if it already ran before the loop.
    [Fact]
    public void Generate_Should_RejectAChildThatRunsAgainInsideTheLoop()
    {
        var run = new CompilationTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Stock;
            [Step] public sealed partial record Wrap<T>(IStep<T> Work, int[] Lines)
            {
                private IStep<T> Execute() => Work.Then(value =>
                    ForEach(Lines, _ => Work.Then(_ => Ok())).Then(_ => Ok(value)));
            }
            """).Run();

        Assert.Equal("FOAM506", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    private static string ItemFacts(string expression)
        => $$"""
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;
            public sealed record Amount(int Value);
            public sealed record Order(List<Amount> Amounts);
            public sealed class Positive;
            public static partial class S
            {
                [Step] public readonly partial record struct LoadOrder
                {
                    private Order Execute() => new([new(3)]);
                }
                [Step] public sealed partial record Check([Ensures<Positive>] Amount Amount)
                {
                    private static bool IsPositive([Proves<Positive>] Amount amount) => amount.Value > 0;

                    private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error("negative");
                }
                [Step] public readonly partial record struct Read([Requires<Positive>] Amount Amount)
                {
                    private int Execute() => Amount.Value;
                }
            }
            [Step] public sealed partial record Collect(Amount[] Amounts, Amount Other)
            {
                private IStep<ImmutableArray<int>> Execute() => {{expression}};
            }
            """;
}
