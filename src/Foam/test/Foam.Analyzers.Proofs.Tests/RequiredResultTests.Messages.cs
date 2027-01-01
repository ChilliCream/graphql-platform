namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    [Theory]
    [InlineData(": Mocha.Mediator.IQuery<Item>", "")]
    [InlineData(": Mocha.Mediator.ICommand<Item>", "")]
    [InlineData(
        "",
        " To leave the check to the caller, write '[return: Requires<Authorized>]' on 'Execute' of 'Read'.")]
    public async Task Analyze_Should_SuggestForwardingOnly_When_TheOperationIsNotAMessageEntry(
        string messageInterface,
        string advice)
    {
        // arrange
        var test = new CompilationTest(
            Steps
                + $$"""
                [Step]
                public sealed partial record Read {{messageInterface}}
                {
                    private IStep<Item> Execute() => Items.LoadRequired(1);
                }
                """,
            withMocha: true,
            withResilience: true);

        // act
        var diagnostic = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        Assert.Equal("FOAM411", diagnostic.Id);
        var line = diagnostic.Location.GetLineSpan().StartLinePosition.Line + 1;
        Assert.Equal(
            "'Items.LoadRequired(1)' requires 'Authorized' on its result before 'Read' succeeds. "
                + $"The successful path 'Items.LoadRequired(1)' at line {line} does not establish it. "
                + "Pass the result to a check that proves 'Authorized'."
                + advice
                + " Do not remove the condition from 'Example.Items.LoadRequired'."
                + DiagnosticMessages.Docs("FOAM411"),
            diagnostic.GetMessage());
    }
}
