using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Foam.Analyzers.Tests;

public partial class ConditionValueTests
{
    internal const string Prices = """
        using Foam;
        using static Foam.Flow;
        namespace Prices;

        public interface IAmount
        {
            int Value { get; }
        }
        public sealed record Cents(int Value) : IAmount
        {
            public static implicit operator Dollars(Cents cents) => new(cents.Value / 100);
        }
        public sealed record Dollars(int Value);
        public sealed record Magnitude(int Value)
        {
            public static implicit operator Magnitude(Cents cents) => new(System.Math.Max(1, cents.Value));
        }
        public sealed record NonPositive;
        public sealed class Positive;

        public static partial class S
        {
            [Step] public sealed partial record Check([Ensures<Positive>] Cents Amount)
            {
                private static bool IsPositive([Proves<Positive>] Cents amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
            }
            [Step] public sealed partial record CheckWhole([Ensures<Positive>] Dollars Amount)
            {
                private static bool IsPositive([Proves<Positive>] Dollars amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
            }
            [Step] public sealed partial record CheckMagnitude([Ensures<Positive>] Magnitude Amount)
            {
                private static bool IsPositive([Proves<Positive>] Magnitude amount) => amount.Value > 0;

                private IStep<Unit> Execute() => IsPositive(Amount) ? Ok() : Error(new NonPositive());
            }
            [Step] public sealed partial record Read([Requires<Positive>] Cents Amount)
            {
                private Result<int> Execute() => Ok(Amount.Value);
            }
            [Step] public sealed partial record ReadWhole([Requires<Positive>] Dollars Amount)
            {
                private Result<int> Execute() => Ok(Amount.Value);
            }
            [Step] public sealed partial record ReadAmount([Requires<Positive>] IAmount Amount)
            {
                private Result<int> Execute() => Ok(Amount.Value);
            }
        }
        """;

    internal const string Imports = """
        using Foam;
        using Prices;
        using static Foam.Flow;
        using static Prices.SExtensions;
        namespace Billing;

        """;

    [Theory]
    [InlineData("Source", false)]
    [InlineData("Metadata", true)]
    public async Task Link_Should_RequireANewCheck_When_AConversionReplacesTheValue(string caseName, bool useMetadata)
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record Factory(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => ReadWhole(Amount!));
            }

            [Step] public sealed partial record Constructor(Cents Amount)
            {
                private IStep<int> Execute() => new S.Check(Amount).Then(_ => new S.ReadWhole((Dollars)Amount));
            }

            [Step] public sealed partial record MapProjection(Cents Amount)
            {
                private IStep<int> Execute()
                    => Ok(Amount).Do(value => Check(value))
                        .Map<Cents, Dollars>(value => value!).Then(value => ReadWhole(value));
            }

            [Step] public sealed partial record OkPayload(Cents Amount)
            {
                private IStep<int> Execute()
                    => Check(Amount).Then(_ => Ok<Dollars>(Amount)).Then(value => ReadWhole(value));
            }

            [Step] public sealed partial record QueryPredicate(Cents Amount)
            {
                private IStep<int> Execute()
                    => from value in Ok(Amount)
                       where CheckMagnitude(value)
                       from result in Read(value)
                       select result;
            }
            """;
        var (test, producer) = CreateTest(source, useMetadata);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            [
                ("FOAM401", DiagnosticMessages.MissingCondition("ReadWhole(Amount!)", "Positive", useMetadata ? "amount" : "Amount", "Amount!")),
                ("FOAM401", DiagnosticMessages.MissingCondition("new S.ReadWhole((Dollars)Amount)", "Positive", useMetadata ? "amount" : "Amount", "(Dollars)Amount")),
                ("FOAM401", DiagnosticMessages.MissingCondition("ReadWhole(value)", "Positive", useMetadata ? "amount" : "Amount", "value")),
                ("FOAM401", DiagnosticMessages.MissingCondition("ReadWhole(value)", "Positive", useMetadata ? "amount" : "Amount", "value")),
                ("FOAM401", DiagnosticMessages.MissingCondition("Read(value)", "Positive", useMetadata ? "amount" : "Amount", "value"))
            ],
            diagnostics.Select(diagnostic => (diagnostic.Id, DiagnosticMessages.ConditionSubject(diagnostic))));
        await run.GetSnapshot(caseName, reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Source", false)]
    [InlineData("Metadata", true)]
    public async Task Link_Should_KeepEvidence_When_AReferenceIsCopiedOrReadOnce(
        string caseName,
        bool useMetadata)
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record ReferenceAlias(Cents Amount)
            {
                private IStep<int> Execute()
                    => from value in Ok(Amount)
                       let same = (IAmount)value
                       where Check(value)
                       from result in ReadAmount(same)
                       select result;
            }

            public sealed record AmountSource(Cents Initial, Cents Other)
            {
                private int _reads;
                public Cents Amount => _reads++ == 0 ? Initial : Other;
            }

            [Step] public sealed partial record ReadOnce(AmountSource Source)
            {
                private IStep<int> Execute()
                    => Ok(Source.Amount).Then(snapshot => Check(snapshot).Then(_ => Read(snapshot)));
            }
            """;
        var (test, producer) = CreateTest(source, useMetadata);

        // act
        var run = test.Run();

        // assert
        var diagnostics = await run.AnalyzeAsync();
        Assert.Empty(diagnostics);
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(issue => issue.Severity >= DiagnosticSeverity.Warning));
        await run.GetSnapshot(caseName, reference: producer, diagnostics: diagnostics).MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("Source", false)]
    [InlineData("Metadata", true)]
    public async Task Link_Should_RequireEvidenceFromBothBranches_When_AValueIsReadAfterTheJoin(
        string caseName,
        bool useMetadata)
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record BothChecked(Cents Amount, Cents Other, bool First)
            {
                private IStep<int> Execute()
                    => (First ? Ok(Amount).Do(value => Check(value)) : Ok(Other).Do(value => Check(value)))
                        .Then(value => Read(value));
            }

            [Step] public sealed partial record OneChecked(Cents Amount, Cents Other, bool First)
            {
                private IStep<int> Execute()
                    => (First ? Ok(Amount).Do(value => Check(value)) : (IStep<Cents>)Ok(Other))
                        .Then(value => Read(value));
            }

            [Step] public sealed partial record Promise([Ensures<Positive>] Cents Amount, bool First)
            {
                private IStep<Unit> Execute() => First ? (IStep<Unit>)Check(Amount) : Ok();
            }

            [Step] public sealed partial record KeptPromise([Ensures<Positive>] Cents Amount, bool First)
            {
                private IStep<Unit> Execute() => First ? (IStep<Unit>)Check(Amount) : Check(Amount);
            }
            """;
        var (test, producer) = CreateTest(source, useMetadata);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            [
                ("FOAM401", DiagnosticMessages.MissingCondition("Read(value)", "Positive", useMetadata ? "amount" : "Amount", "value")),
                ("FOAM402", "'Promise' does not establish 'Positive' on 'Amount'.")
            ],
            diagnostics.Select(diagnostic => (diagnostic.Id, DiagnosticMessages.ConditionSubject(diagnostic))));
        await run.GetSnapshot(caseName, reference: producer, diagnostics: diagnostics)
            .MatchMarkdownAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Run_Should_RejectRoundedZero_When_TheConvertedValueIsChecked()
    {
        // arrange
        var source = Imports + """
            [Step] public sealed partial record ReadDollars(Cents Amount)
            {
                private IStep<int> Execute()
                    => Ok<Dollars>(Amount).Then(whole => CheckWhole(whole).Then(_ => ReadWhole(whole)));
            }

            public static class PriceProbe
            {
                public static async System.Threading.Tasks.Task<(bool, string, int)> Run()
                {
                    IStep<int> small = new ReadDollars(new Cents(50));
                    IStep<int> large = new ReadDollars(new Cents(150));
                    var rejected = await new StepExecutor().ExecuteAsync<int>(small);
                    var accepted = await new StepExecutor().ExecuteAsync<int>(large);
                    return (rejected.IsOk, rejected.Error.Type.Name, accepted.Value);
                }
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);
        var run = test.Run();
        var context = new AssemblyLoadContext(nameof(ConditionValueTests), isCollectible: true);

        try
        {
            // act
            using var image = new MemoryStream();
            var emission = run.Output.Emit(image, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Empty(emission.Diagnostics.Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
            image.Position = 0;
            var assembly = context.LoadFromStream(image);
            var probe = assembly.GetType("Billing.PriceProbe", throwOnError: true)!.GetMethod("Run")!;
            var result = await (Task<(bool, string, int)>)probe.Invoke(null, null)!;

            // assert
            run.AssertValid();
            Assert.Empty(await run.AnalyzeAsync());
            Assert.Equal((false, "NonPositive", 1), result);
        }
        finally
        {
            context.Unload();
        }
    }

    [Fact]
    public async Task Link_Should_KeepEvidence_When_AnArrayOrGenericViewWidens()
    {
        // arrange
        var source = Imports + """
            public interface IView<out T>
            {
                T Item { get; }
            }

            public sealed record View<T>(T Item) : IView<T>;
            public sealed record Tree<T>(T Value) : IView<Tree<T>>
            {
                public Tree<T> Item => this;
            }

            public static partial class S
            {
                [Step] public sealed partial record CheckArray([Ensures<Positive>] Cents[] Items)
                {
                    private static bool IsPositive([Proves<Positive>] Cents[] items) => items.Length > 0 && items[0].Value > 0;

                    private IStep<Unit> Execute()
                        => IsPositive(Items) ? Ok() : Error(new NonPositive());
                }
                [Step] public sealed partial record CheckView([Ensures<Positive>] View<Cents> Box)
                {
                    private static bool IsPositive([Proves<Positive>] View<Cents> box) => box.Item.Value > 0;

                    private IStep<Unit> Execute() => IsPositive(Box) ? Ok() : Error(new NonPositive());
                }
                [Step] public sealed partial record ReadView([Requires<Positive>] IAmount[] Items, [Requires<Positive>] IView<IAmount> Box)
                {
                    private Result<int> Execute() => Ok(Items[0].Value + Box.Item.Value);
                }
            }
            [Step] public sealed partial record ReadValues(Cents[] Items, View<Cents> Box, Tree<int> Tree)
            {
                private IStep<int> Execute()
                    => S.CheckArray(Items).Then(_ => S.CheckView(Box)).Then(_ => S.ReadView(Items, Box));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata: false);

        // act
        var run = test.Run();

        // assert
        run.AssertValid();
        Assert.Empty(await run.AnalyzeAsync());
    }

    internal static (CompilationTest Test, RunResult? Producer) CreateTest(
        string source,
        bool useMetadata,
        string declarations = Prices)
    {
        if (useMetadata)
        {
            var producer = new CompilationTest(declarations, "Prices").Run();
            return (new CompilationTest(source, reference: producer.EmitReference(metadataOnly: true)), producer);
        }

        var test = new CompilationTest(source);
        test.Add(declarations, "Prices.cs");
        return (test, null);
    }
    internal static IEnumerable<(string Record, string Id, string Message)> DescribeIssues(
        RunResult run,
        IEnumerable<Diagnostic> diagnostics)
    {
        foreach (var issue in diagnostics)
        {
            var root = run.Input.SyntaxTrees.Single(tree => tree.FilePath == issue.Location.GetLineSpan().Path)
                .GetRoot(TestContext.Current.CancellationToken);
            var declaration = root.FindToken(issue.Location.SourceSpan.Start).Parent!
                .AncestorsAndSelf().OfType<RecordDeclarationSyntax>().First();
            yield return (declaration.Identifier.ValueText, issue.Id, DiagnosticMessages.ConditionSubject(issue));
        }
    }
}
