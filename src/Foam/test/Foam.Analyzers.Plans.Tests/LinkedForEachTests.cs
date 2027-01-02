using Foam.Analyzers.Filters;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public sealed class LinkedForEachTests
{
    private const string Stock = """
        using System.Collections.Immutable;
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;
        namespace Stock;

        public sealed record Amount(int Value);
        public sealed record Rejected;
        public sealed class Positive;

        public static partial class S
        {
            [Step] public readonly partial record struct LoadOrder
            {
                private Order Execute() => new();
            }
            [Step] public readonly partial record struct Read
            {
                private Result<int> Execute([Scoped] Amount item) =>
                    item.Value > 0 ? Ok(item.Value) : Error(new Rejected());
            }
        }
        [Step] public readonly partial record struct Collect
        {
            private IStep<ImmutableArray<int>> Execute() => BODY;
        }
        [Step] public readonly partial record struct Caller
        {
            private IStep<ImmutableArray<int>> Execute() => new Collect().Then(items => Ok(items));
        }
        [Step] public readonly partial record struct Caller2
        {
            private IStep<ImmutableArray<int>> Execute() => new Caller().Then(items => Ok(items));
        }
        """;

    private const string Order = """
        using System.Collections.Generic;
        namespace Stock;
        public sealed class Order
        {
            public List<Amount> Amounts => [new(3)];
        }
        """;

    private const string FactSteps = """
        using System.Collections.Generic;
        using System.Collections.Immutable;
        using Foam;
        using static Foam.Flow;
        using static Stock.SExtensions;
        namespace Stock;
        public sealed record Amount(int Value);
        public sealed record Group(List<Amount> Amounts);
        public sealed record Order(List<Amount> Amounts, List<Group> Groups);
        public sealed class Positive;
        public static partial class S
        {
            [Step] public readonly partial record struct LoadOrder
            {
                private Order Execute() => new([new(3)], [new([new(4)])]);
            }
            [Step] public readonly partial record struct Check<T>([Proves<Positive>] T Amount)
            {
                private Unit Execute() => default;
            }
            [Step] public readonly partial record struct Read<T>([Requires<Positive>] T Amount)
            {
                private int Execute() => 1;
            }
        }
        [Step] public readonly partial record struct Collect(Amount Other)
        {
            private IStep<RESULT> Execute() => BODY;
        }
        """;

    [Theory]
    [InlineData("LoadOrder().Then(order => ForEach(order.Amounts, item => Provide(Read(), item)))", true)]
    [InlineData("LoadOrder().Then(order => ForEach(order.Amounts, (Amount item) => Provide(Read(), item)))", false)]
    [InlineData("ForEach(new[] { new Amount(1) }, item => Provide(Read(), item))", false)]
    [InlineData("Ok(ImmutableArray<int>.Empty)", false)]
    public void Inspect_Should_ProjectOnlyPlansWithUnresolvedLoopItems(string body, bool pending)
    {
        var test = ContractTest(body, Order);
        var compilation = test.Compilation;
        var cache = new DeclarationSurface(compilation).CreateInspectionCache();

        var batch = cache.InspectBatch(compilation, TestContext.Current.CancellationToken);

        if (pending)
        {
            Assert.NotNull(batch.ForEach);
            Assert.Equal("Collect", Assert.Single(batch.ForEach.Plans).Contract.Name);
        }
        else
        {
            Assert.Null(batch.ForEach);
        }
        test.Run().AssertValid();
    }

    [Theory]
    [InlineData("LoadOrder().Then(order => ForEach(order.Amounts, item => Provide(Read(), item)))")]
    [InlineData(
        "from order in LoadOrder() from amounts in ForEach(order.Amounts, item => Provide(Read(), item)) select amounts")]
    public void Generate_Should_PublishTheCompletedLoopErrors_ToBothCallers(string body)
    {
        var test = ContractTest(body, Order);

        var run = test.Run();

        run.AssertValid();
        AssertRejected(run);
    }

    [Fact]
    public void Generate_Should_ReuseTheCompletedCallerContracts_When_AnUnrelatedBodyChanges()
    {
        var test = ContractTest(
            "LoadOrder().Then(order => ForEach(order.Amounts, item => Provide(Read(), item)))",
            Order);
        test.Add("class Other { int Value() => 1; }", "Other.cs");
        test.Run().AssertValid();

        test.Replace("Other.cs", "class Other { int Value() => 2; }");
        var after = test.Run();

        after.AssertValid();
        AssertRejected(after);
        Assert.Equal(1, after.Count("Foam.Link", IncrementalStepRunReason.Cached));
        Assert.Equal(1, after.Count("Foam.Analyze.Root", IncrementalStepRunReason.Cached));
    }

    [Fact]
    public void Generate_Should_RefreshTheLoopContract_When_OnlyTheSourceMemberTypeChanges()
    {
        const string body = "LoadOrder().Then(order => ForEach(order.Amounts, item => Provide(Read(), item)))";
        const string ordersWithoutResource = """
            using System.Collections.Generic;
            namespace Stock;
            public sealed class Order
            {
                public List<int> Amounts => [3];
            }
            """;
        var test = ContractTest(body, ordersWithoutResource);
        var before = test.Run();
        before.AssertValid();
        var contract = Assert.Single(
            before.Output.GetTypeByMetadataName("Stock.Caller2")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.Equal(
            "Amount",
            Assert
                .IsType<ITypeSymbol>(Assert.Single(contract.ConstructorArguments[2].Values).Value, exactMatch: false)
                .Name);

        test.Replace("Order.cs", Order);
        var after = test.Run();

        after.AssertValid();
        AssertRejected(after);
        contract = Assert.Single(
            after.Output.GetTypeByMetadataName("Stock.Caller2")!.GetAttributes(),
            attribute => attribute.AttributeClass?.Name == "StepContractAttribute");
        Assert.True(contract.ConstructorArguments.Length == 1 || contract.ConstructorArguments[2].Values.IsEmpty);
        AssertRejected(test.RunFresh());
    }

    [Theory]
    [InlineData(
        "ImmutableArray<int>",
        "LoadOrder().Then(order => ForEach(order.Amounts, item => Check<Amount>(item).Then(_ => Read<Amount>(item))))")]
    [InlineData(
        "ImmutableArray<int>",
        "from order in LoadOrder() from amounts in ForEach(order.Amounts, item => Check<Amount>(item).Then(_ => Read<Amount>(item))) select amounts")]
    [InlineData(
        "ImmutableArray<ImmutableArray<int>>",
        "LoadOrder().Then(order => ForEach(order.Groups, group => ForEach(group.Amounts, item => Check<Amount>(item).Then(_ => Read<Amount>(item)))))")]
    public void Generate_Should_UseTheInferredType_ForItemFacts(string result, string body)
    {
        var run = FactTest(result, body).Run();

        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_UseLinkedItemFacts_When_AForEachBodyRecurses()
    {
        var run = FactTest(
                "ImmutableArray<int>",
                """
                Other.Value <= 0 ? Ok(ImmutableArray<int>.Empty) : LoadOrder().Then(order =>
                    ForEach(order.Amounts, item => Check<Amount>(item).Then(_ => Read<Amount>(item))
                        .Then(value => new Collect(new Amount(0)).Map(_ => value))))
                """)
            .Run();

        run.AssertValid();
    }

    [Fact]
    public void Generate_Should_UseTheLinkedResultTypeParameter_ForItemFacts()
    {
        const string source = """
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
                    ForEach(order.Items, item => Check<T>(item).Then(_ => Read<T>(item))))
                    .Then(_ => Next);
            }
            """;

        var run = new CompilationTest(source).Run();

        run.AssertValid();
    }

    // Guards: inferring the item type does not establish the condition on any value.
    [Theory]
    [InlineData("ImmutableArray<int>", "LoadOrder().Then(order => ForEach(order.Amounts, item => Read<Amount>(item)))")]
    [InlineData(
        "ImmutableArray<int>",
        "LoadOrder().Then(order => ForEach(order.Amounts, item => Check<Amount>(Other).Then(_ => Read<Amount>(item))))")]
    [InlineData(
        "int",
        "LoadOrder().Then(order => ForEach(order.Amounts, _ => Check<Amount>(Other))).Then(_ => Read<Amount>(Other))")]
    [InlineData(
        "ImmutableArray<ImmutableArray<int>>",
        "LoadOrder().Then(order => ForEach(order.Amounts, outer => ForEach(order.Amounts, inner => Check<Amount>(inner).Then(_ => Read<Amount>(outer)))))")]
    public void Generate_Should_RejectFacts_OnUncheckedValues(string result, string body)
    {
        var run = FactTest(result, body).Run();

        Assert.Equal("FOAM401", Assert.Single(run.GeneratorDiagnostics).Id);
    }

    private static void AssertRejected(RunResult run)
    {
        foreach (var step in new[] { "Collect", "Caller", "Caller2" })
        {
            var error =
                Assert.IsType<INamedTypeSymbol>(
                    run.Output.GetTypeByMetadataName($"Stock.{step}+Error"),
                    exactMatch: false);
            Assert.Contains(error.GetUnionCaseFactories(), ctor => ctor.Parameters is [{ Type.Name: "Rejected" }]);
        }
    }

    private static CompilationTest ContractTest(string body, string order)
    {
        var test = new CompilationTest(Stock.Replace("BODY", body, StringComparison.Ordinal));
        test.Add(order, "Order.cs");
        return test;
    }

    private static CompilationTest FactTest(string result, string body)
        => new(
            FactSteps
                .Replace("RESULT", result, StringComparison.Ordinal)
                .Replace("BODY", body, StringComparison.Ordinal));
}
