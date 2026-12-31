using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Tests;

public partial class ConditionValueTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Link_Should_KeepEvidenceForTheSameArray_When_ViewedThroughAListOrCollection(bool useMetadata)
    {
        // arrange
        var declarations = "using System.Collections.Generic;\n" + Prices + """

            public static partial class S
            {
                [Step] public sealed partial record CheckArray([Ensures<Positive>] Cents[] Items)
                {
                    private static bool IsPositive([Proves<Positive>] Cents[] items) => items.Length > 0 && items[0].Value > 0;

                    private IStep<Unit> Execute()
                        => IsPositive(Items) ? Ok() : Error(new NonPositive());
                }

                [Step] public sealed partial record ReadList([Requires<Positive>] IList<IAmount> Items)
                {
                    private Result<int> Execute() => Ok(Items[0].Value);
                }

                [Step] public sealed partial record ReadCollection([Requires<Positive>] ICollection<IAmount> Items)
                {
                    private Result<int> Execute() => Ok(((IList<IAmount>)Items)[0].Value);
                }
            }
            """;
        var source = Imports + """
            [Step] public sealed partial record SameArray(Cents[] Items)
            {
                private IStep<int> Execute()
                    => CheckArray(Items).Then(_ => ReadList(Items)).Then(_ => ReadCollection(Items));
            }

            [Step] public sealed partial record ArrayQuery(Cents[] Items)
            {
                private IStep<int> Execute()
                    => from items in Ok(Items)
                       where CheckArray(items)
                       from first in ReadList(items)
                       from second in ReadCollection(items)
                       select first + second;
            }

            [Step] public sealed partial record OtherList(Cents[] Items, Cents[] Other)
            {
                private IStep<int> Execute() => CheckArray(Items).Then(_ => ReadList(Other));
            }

            [Step] public sealed partial record OtherCollection(Cents[] Items, Cents[] Other)
            {
                private IStep<int> Execute() => CheckArray(Items).Then(_ => ReadCollection(Other));
            }
            """;
        var (test, _) = CreateTest(source, useMetadata, declarations);

        // act
        var run = test.Run();
        var diagnostics = await run.AnalyzeAsync();

        // assert
        Assert.Empty(run.Output.GetDiagnostics(TestContext.Current.CancellationToken)
            .Where(diagnostic => diagnostic.Severity >= DiagnosticSeverity.Warning));
        Assert.Equal(
            [
                ("OtherList", "FOAM401", DiagnosticMessages.MissingCondition("ReadList(Other)", "Positive", useMetadata ? "items" : "Items", "Other")),
                ("OtherCollection", "FOAM401", DiagnosticMessages.MissingCondition("ReadCollection(Other)", "Positive", useMetadata ? "items" : "Items", "Other"))
            ],
            DescribeIssues(run, diagnostics));
    }
}
