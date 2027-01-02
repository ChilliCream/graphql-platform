using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class ParallelForEachGeneratorTests
{
    private const string Prices = """
        using System.Linq;
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;
        namespace Stock;

        public sealed record UnknownSku(string Sku);
        public static partial class S
        {
            [Step] public readonly partial record struct GetPrice(string Sku)
            {
                private Result<int> Execute() => Sku.Length > 0 ? Ok(Sku.Length) : Error(new UnknownSku(Sku));
            }
        }
        [Step] public readonly partial record struct PriceLines(string[] Skus, int Width)
        {
            private IStep<int> Execute() =>
                from prices in ParallelForEach(Skus, sku => GetPrice(sku), maxDegreeOfParallelism: Width)
                select prices.Sum();
        }
        """;

    private const string Orders = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;
        namespace Stock;

        public sealed record Amount(int Value);
        public sealed record Group(List<Amount> Amounts);
        public sealed record Order(List<Amount> Amounts, List<Group> Groups);
        public sealed record Rejected;
        public sealed class Positive;
        public static partial class S
        {
            [Step] public readonly partial record struct LoadOrder
            {
                private Order Execute() => new([new(3)], [new([new(4)])]);
            }
            [Step] public sealed partial record Check([Ensures<Positive>] Amount Amount)
            {
                private static bool IsPositive([Proves<Positive>] Amount amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new Rejected());
            }
            [Step] public readonly partial record struct Read([Requires<Positive>] Amount Amount)
            {
                private int Execute() => Amount.Value;
            }
        }
        [Step] public readonly partial record struct Collect
        {
            private IStep<RESULT> Execute() => BODY;
        }
        [Step] public readonly partial record struct Caller
        {
            private IStep<RESULT> Execute() => new Collect().Then(items => Ok(items));
        }
        [Step] public readonly partial record struct Caller2
        {
            private IStep<RESULT> Execute() => new Caller().Then(items => Ok(items));
        }
        """;

    [Fact]
    public async Task Generate_Should_EmitNodesAndCompiledSite_When_ParallelForEachHasALimit()
    {
        // arrange
        var test = CreateTest(Prices);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var generated = run.GetSource("Foam.PlanNodes.Stock.PriceLines.0");
        Assert.Contains("PlanNode.ParallelForEach", generated);
        Assert.Contains("RunParallelForEachAsync", generated);
        await run.GetSnapshot().MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public void Generate_Should_CollectNothing_When_TheBodyReturnsUnit()
    {
        // arrange
        var test = CreateTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;

            public static partial class S
            {
                [Step] public readonly partial record struct Ship(int Line)
                {
                    private Unit Execute() => default;
                }
            }
            [Step] public readonly partial record struct ShipLines(int[] Lines)
            {
                private IStep<Unit> Execute() => ParallelForEach(Lines, line => Ship(line));
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var generated = run.GetSource("Foam.PlanNodes.Stock.ShipLines.0");
        Assert.Contains("null, false, ", generated);
        Assert.Contains(", -1, false, context)", generated);
    }

    [Fact]
    public void Generate_Should_IncludeTheBodyErrors_When_AStepUsesParallelForEach()
    {
        // arrange
        var test = CreateTest(Prices);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        var error = run.Output.GetTypeByMetadataName("Stock.PriceLines+Error");
        Assert.NotNull(error);
        Assert.Contains(error.GetUnionCaseFactories(), ctor => ctor.Parameters is [{ Type.Name: "UnknownSku" }]);
    }

    [Theory]
    [InlineData(
        "ImmutableArray<int>",
        "LoadOrder().Then(order => ParallelForEach(order.Amounts, item => Check(item).Then(_ => Read(item))))")]
    [InlineData(
        "ImmutableArray<int>",
        """
            from order in LoadOrder()
            from amounts in ParallelForEach(
                order.Amounts,
                item => Check(item).Then(_ => Read(item)),
                maxDegreeOfParallelism: order.Amounts.Count)
            select amounts
            """)]
    [InlineData(
        "ImmutableArray<int>",
        """
            LoadOrder().Then(order => ParallelForEach(
                maxDegreeOfParallelism: 2,
                body: item => Check(item).Then(_ => Read(item)),
                source: order.Amounts))
            """)]
    [InlineData(
        "ImmutableArray<ImmutableArray<int>>",
        """
            LoadOrder().Then(order => ParallelForEach(
                order.Groups,
                group => ParallelForEach(group.Amounts, item => Check(item).Then(_ => Read(item)), 2)))
            """)]
    public void Generate_Should_PublishTheBodyErrorsToBothCallers_When_TheItemTypeIsLinked(string result, string body)
    {
        // arrange
        var test = CreateTest(
            Orders.Replace("RESULT", result, StringComparison.Ordinal).Replace("BODY", body, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        foreach (var step in new[] { "Collect", "Caller", "Caller2" })
        {
            var error = run.Output.GetTypeByMetadataName($"Stock.{step}+Error");
            Assert.NotNull(error);
            Assert.Contains(error.GetUnionCaseFactories(), ctor => ctor.Parameters is [{ Type.Name: "Rejected" }]);
        }
    }

    [Fact]
    public void Generate_Should_UseTheLinkedTypeParameter_When_TheItemTypeIsGeneric()
    {
        // arrange
        var test = CreateTest(
            """
            using System.Collections.Generic;
            using System.Collections.Immutable;
            using Foam;
            using static Foam.Flow;
            using static Stock.SExtensions;
            namespace Stock;
            public sealed class Checked;
            public sealed record Order<T>(List<T> Items);
            public static partial class S
            {
                [Step] public sealed partial record Load<T>(IStep<T> Next)
                {
                    private IStep<T> Execute() => Next;
                }
                [Step] public readonly partial record struct Check<T>([Proves<Checked>] T Item)
                {
                    private Unit Execute() => default;
                }
                [Step] public readonly partial record struct Read<T>([Requires<Checked>] T Item)
                {
                    private Unit Execute() => default;
                }
            }
            [Step] public sealed partial record Collect<TResult, T>(IStep<TResult> Next, Order<T> Order)
            {
                private IStep<TResult> Execute() => Load<Order<T>>(Ok(Order)).Then(order =>
                    ParallelForEach(order.Items, item => Check<T>(item).Then(_ => Read<T>(item))))
                    .Then(_ => Next);
            }
            """);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
    }

    [Theory]
    [InlineData("int", "ParallelForEach(Amounts, _ => Check(Other)).Then(_ => Read(Other))")]
    [InlineData("ImmutableArray<int>", "ParallelForEach(Amounts, amount => Read(amount))")]
    public void Generate_Should_RejectTheRead_When_TheLoopEstablishesNoFactForIt(string result, string expression)
    {
        // arrange
        var test = CreateTest(ItemFacts(expression, result));

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Theory]
    [InlineData("Check(Other).Then(_ => ParallelForEach(Amounts, _ => Read(Other)))")]
    [InlineData("ParallelForEach(Amounts, amount => Check(amount).Then(_ => Read(amount)))")]
    public void Generate_Should_AcceptTheRead_When_TheFactHoldsInsideTheBody(string expression)
    {
        // arrange
        var test = CreateTest(ItemFacts(expression));

        // act
        var run = test.Run();

        // assert
        Assert.Empty(run.GeneratorDiagnostics);
        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_ReportAChildThatRunsAgain_When_TheBodyRunsTheWrapperChild()
    {
        // arrange
        var test = CreateTest(
            """
            using Foam;
            using static Foam.Flow;
            namespace Stock;
            [Step] public sealed partial record Wrap<T>(IStep<T> Work, int[] Lines)
            {
                private IStep<T> Execute() => Work.Then(value =>
                    ParallelForEach(Lines, _ => Work.Then(_ => Ok())).Then(_ => Ok(value)));
            }
            """);

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM506", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_ReuseTheSemanticRead_When_AnUnrelatedFileIsEdited()
    {
        // arrange
        var test = CreateTest(Prices);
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

    [Theory]
    [InlineData("ForEach")]
    [InlineData("ParallelForEach")]
    public void Generate_Should_NameTheOperator_When_TheItemTypeIsUnknown(string operation)
    {
        // arrange
        var test = CreateTest(
            Orders
                .Replace("RESULT", "ImmutableArray<int>", StringComparison.Ordinal)
                .Replace(
                    "BODY",
                    $"LoadOrder().Then(order => {operation}(order.Missing, item => Check(item).Map(_ => 1)))",
                    StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", error.Id);
        Assert.Contains($"The generator cannot infer the {operation} item type.", error.GetMessage());
        Assert.Contains("Write the item type: '(Line line) => ...'.", error.GetMessage());
    }

    [Theory]
    [InlineData("GetPrice")]
    [InlineData("sku => { return GetPrice(sku); }")]
    public void Generate_Should_RejectTheBody_When_ItIsNotAnExpressionLambda(string body)
    {
        // arrange
        var test = CreateTest(Prices.Replace("sku => GetPrice(sku)", body, StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        Assert.Equal("FOAM201", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    [Fact]
    public void Generate_Should_RejectTheLimit_When_ItWritesACompositionValue()
    {
        // arrange
        var test = CreateTest(
            Prices.Replace(
                "from prices in ParallelForEach(Skus, sku => GetPrice(sku), maxDegreeOfParallelism: Width)",
                """
                from width in Ok(Width)
                        from prices in ParallelForEach(Skus, sku => GetPrice(sku), maxDegreeOfParallelism: width++)
                """,
                StringComparison.Ordinal));

        // act
        var run = test.Run();

        // assert
        var error = Assert.Single(run.GeneratorDiagnostics);
        Assert.Equal("FOAM201", error.Id);
        Assert.Contains("writes 'width'", error.GetMessage());
    }

    [Fact]
    public void Generate_Should_ComposeTheStep_When_AnApplicationStepIsNamedParallelForEach()
    {
        // arrange
        var test = CreateTest(
            """
            using Foam;
            using static Foam.Flow;
            using static Jobs.SExtensions;
            namespace Stock;
            [Step] public readonly partial record struct Total
            {
                private IStep<int> Execute() => ParallelForEach(2, 3);
            }
            """);
        test.Add(
            """
            using Foam;
            namespace Jobs;
            public static partial class S
            {
                [Step] public readonly partial record struct ParallelForEach(int Count, int Width)
                {
                    private int Execute() => Count * Width;
                }
            }
            """,
            "Jobs.cs");

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.DoesNotContain("PlanNode.ParallelForEach", run.GetSource("Foam.PlanNodes.Stock.Total.0"));
    }

    private static string ItemFacts(string expression, string result = "ImmutableArray<int>")
        => $$"""
            using System.Collections.Immutable;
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
            [Step] public sealed partial record Collect(Amount[] Amounts, Amount Other)
            {
                private IStep<{{result}}> Execute() => {{expression}};
            }
            """;

    // Most bodies here are synchronous leaves, which FOAM226 reports. ParallelForEachDiagnosticTests covers it.
    private static CompilationTest CreateTest(string source)
    {
        var test = new CompilationTest(source);
        var options = test.Compilation.Options;
        test.SetOptions(
            options.WithSpecificDiagnosticOptions(
                options.SpecificDiagnosticOptions.SetItem("FOAM226", ReportDiagnostic.Suppress)));
        return test;
    }
}
