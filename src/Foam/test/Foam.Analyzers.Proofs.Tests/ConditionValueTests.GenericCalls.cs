using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class ConditionValueTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_UseTheConstructedInputType_When_AProvenGenericWrapperReceivesAnAlias(
        bool useMetadata)
    {
        // arrange
        var declarations = Prices + """

            public static partial class S
            {
                [Step] public sealed partial record CheckThrough<T, TState>(
                    IStep<T> Next, [Requires<Positive>, Ensures<Positive>] TState Amount)
                {
                    private IStep<T> Execute() => Next;
                }

                [Step] public sealed partial record ReadThrough<T, TState>(
                    IStep<T> Next, [Requires<Positive>] TState Amount)
                {
                    private IStep<T> Execute() => Next;
                }

                [Step] public sealed partial record ReadPair<T, TState>(
                    IStep<T> Next, [Requires<Positive>] TState Amount, TState Extra)
                {
                    private IStep<T> Execute() => Next;
                }

                [Step] public sealed partial record ReadShared<TState>(IStep<TState> Next, [Requires<Positive>] TState Amount)
                {
                    private IStep<TState> Execute() => Next.Then(_ => Ok(Amount));
                }

                [Step] public sealed partial record GetWhole(Dollars Amount)
                {
                    private Result<Dollars> Execute() => Ok(Amount);
                }
            }
            """;
        var source = Imports + """
            [Step] public sealed partial record Inferred(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount)
                    .Then(_ => CheckThrough(Ok(), Amount)).Then(_ => ReadThrough(Ok(50), Amount));
            }

            [Step] public sealed partial record Explicit(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount)
                    .Then(_ => CheckThrough<Unit, Cents>(Ok(), Amount))
                    .Then(_ => ReadThrough<int, IAmount>(Ok(50), Amount));
            }

            [Step] public sealed partial record Constructed(Cents Amount)
            {
                private IStep<int> Execute() => new S.Check(Amount)
                    .Then(_ => new S.CheckThrough<Unit, Cents>(Ok(), Amount))
                    .Then(_ => new S.ReadThrough<int, Cents>(Ok(50), Amount));
            }

            [Step] public sealed partial record SameTypePair(Cents Amount, Cents Other)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => ReadPair(Ok(50), Amount, Other));
            }

            [Step] public sealed partial record GeneratedChild(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => ReadThrough(Read(Amount), Amount));
            }

            [Step] public sealed partial record InferredAlias(Cents Amount)
            {
                private IStep<int> Execute() => Ok(Amount).Then(value =>
                    Check(value).Then(_ => ReadThrough(Ok(50), value)));
            }

            [Step] public sealed partial record QueryChild(Cents Amount, Cents Other)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ =>
                    ReadPair(next: from value in Read(Amount) select value + 1, amount: Amount, extra: Other));
            }

            [Step] public sealed partial record SharedKnown(Cents Amount)
            {
                private IStep<Cents> Execute() => Check(Amount).Then(_ => ReadShared(Ok<Cents>(Amount), Amount));
            }

            [Step] public sealed partial record SharedConverted(Cents Amount)
            {
                private IStep<Dollars> Execute() => Check(Amount).Then(_ => ReadShared(GetWhole(new Dollars(7)), Amount));
            }

            [Step] public sealed partial record ConvertedWithGeneratedChild(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => ReadPair(Read(Amount), Amount, new Dollars(17)));
            }

            [Step] public sealed partial record Unchecked(Cents Amount)
            {
                private IStep<int> Execute() => ReadThrough(Ok(50), Amount);
            }

            [Step] public sealed partial record Converted(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => ReadThrough<int, Dollars>(Ok(50), Amount));
            }

            [Step] public sealed partial record ConstructedConversion(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => new S.ReadThrough<int, Dollars>(Ok(50), Amount));
            }

            [Step] public sealed partial record DifferentTypes(Cents Amount)
            {
                private IStep<int> Execute() => Check(Amount).Then(_ => ReadPair(Ok(50), Amount, new Dollars(17)));
            }

            [Step] public sealed partial record ChildAsData
            {
                private readonly IStep<Unit> _data = Ok();

                private IStep<int> Execute() => ReadThrough<int, IStep<Unit>>(Ok(50), _data);
            }
            """;
        var (test, _) = CreateTest(source, useMetadata, declarations);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.DoesNotContain(run.GeneratorDiagnostics, issue => issue.Id == "FOAM201");
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            [
                ("SharedConverted", "FOAM401", DiagnosticMessages.MissingCondition("ReadShared(GetWhole(new Dollars(7)), Amount)", "Positive", useMetadata ? "amount" : "Amount", "Amount")),
                ("ConvertedWithGeneratedChild", "FOAM401", DiagnosticMessages.MissingCondition("ReadPair(Read(Amount), Amount, new Dollars(17))", "Positive", useMetadata ? "amount" : "Amount", "Amount")),
                ("Unchecked", "FOAM401", DiagnosticMessages.MissingCondition("ReadThrough(Ok(50), Amount)", "Positive", useMetadata ? "amount" : "Amount", "Amount")),
                ("Converted", "FOAM401", DiagnosticMessages.MissingCondition("ReadThrough<int, Dollars>(Ok(50), Amount)", "Positive", useMetadata ? "amount" : "Amount", "Amount")),
                ("ConstructedConversion", "FOAM401", DiagnosticMessages.MissingCondition("new S.ReadThrough<int, Dollars>(Ok(50), Amount)", "Positive", useMetadata ? "amount" : "Amount", "Amount")),
                ("DifferentTypes", "FOAM401", DiagnosticMessages.MissingCondition("ReadPair(Ok(50), Amount, new Dollars(17))", "Positive", useMetadata ? "amount" : "Amount", "Amount")),
                ("ChildAsData", "FOAM401", DiagnosticMessages.MissingCondition("ReadThrough<int, IStep<Unit>>(Ok(50), _data)", "Positive", useMetadata ? "amount" : "Amount", "_data"))
            ],
            DescribeIssues(run, diagnostics));
    }
}
