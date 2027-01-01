namespace Foam.Analyzers.Tests;

public sealed partial class RequiredResultTests
{
    private const string ForwardOperation =
        " To leave the check to the caller, write '[return: Requires<Authorized>]' on 'Execute' of 'Operation'.";

    [Theory]
    [InlineData(".Do(i => When(Flag, Error(new Denied())))", "Error(new Denied())", "The successful path")]
    [InlineData(".Do(i => When(Flag, Error(new Denied()))).Do(_ => Ok())", "Ok()", "The successful path")]
    [InlineData(".Do(i => When(Flag, Items.Check(Other)))", "Items.Check(Other)", "The successful path")]
    [InlineData(
        ".Do(i => When(Flag, Items.Check(i)))",
        "When(Flag, Items.Check(i))",
        "The path that skips the step in")]
    [InlineData(
        ".Do(i => When(i is null, Ok()))",
        "Ok()",
        "The successful path",
        "Operators.OrNull(Items.Load(1))",
        "Item?")]
    public async Task Analyze_Should_NameTheSkippedPathOnly_When_WhenCanEstablishTheCondition(
        string continuation,
        string path,
        string description,
        string source = "Items.Load(1)",
        string type = "Item")
    {
        // arrange
        var test = Create(type, source + "\n    " + continuation);

        // act
        var run = test.Run();
        var error = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM411", error.Id);
        var line = error.Location.GetLineSpan().StartLinePosition.Line + 2;
        Assert.Equal(
            "'Items.Load(1)' requires 'Authorized' on its result before 'Operation' succeeds. "
                + $"{description} '{path}' at line {line} does not establish it. "
                + "Pass the result to a check that proves 'Authorized'."
                + ForwardOperation
                + " Do not remove the condition from 'Example.Items.Load'."
                + DiagnosticMessages.Docs("FOAM411"),
            error.GetMessage());
        Assert.Equal(path, Text(run, Assert.Single(error.AdditionalLocations)));
    }

    [Fact]
    public async Task Analyze_Should_ReportOneMissingCheck_When_TheWrapperRequiresTheSameCheck()
    {
        // arrange
        var test = Create("Item", "new ForwardChild(Items.Load(1))");
        test.Add(
            """
            using Foam;
            namespace Example;

            [Step]
            public sealed partial record ForwardChild(IStep<Item> Next)
            {
                [return: Requires<Authorized>]
                private IStep<Item> Execute() => Next;
            }
            """,
            "ForwardChild.cs");

        // act
        var error = Assert.Single(await test.Run().AnalyzeAsync());

        // assert
        Assert.Equal("FOAM411", error.Id);
        var line = error.Location.GetLineSpan().StartLinePosition.Line + 1;
        Assert.Equal(
            "'Items.Load(1)' requires 'Authorized' on its result before 'Operation' succeeds. "
                + $"The successful path 'new ForwardChild(Items.Load(1))' at line {line} does not establish it. "
                + "Pass the result to a check that proves 'Authorized'."
                + ForwardOperation
                + " Do not remove the condition from 'Example.Items.Load'."
                + DiagnosticMessages.Docs("FOAM411"),
            error.GetMessage());
    }

    [Fact]
    public async Task Analyze_Should_ReportIndependentMissingChecks_When_AProofHasNoNamedInput()
    {
        // arrange
        var test = Create(
            "Item",
            "from a in Items.Load(1) from b in Items.Load(2) where Items.Check(new Item(3)) select a");

        // act
        var errors = await test.Run().AnalyzeAsync();

        // assert
        Assert.Collection(
            errors,
            error => AssertMissingCheck(error, 1, forward: true),
            error => AssertMissingCheck(error, 2, forward: false),
            error =>
                Assert.Equal(
                    (
                        "FOAM404",
                        "'Items.Check(new Item(3))' establishes 'Authorized' on input 'Item', "
                            + "but there is no named value. Found 'new Item(3)' for 'Item'. "
                            + "Bind the value before the call. Pass the same name to 'Example.Items.Check'."
                            + DiagnosticMessages.Docs("FOAM404")),
                    (error.Id, error.GetMessage())));

        static void AssertMissingCheck(Microsoft.CodeAnalysis.Diagnostic error, int id, bool forward)
        {
            var line = error.Location.GetLineSpan().StartLinePosition.Line + 1;
            var advice = forward ? ForwardOperation : "";
            Assert.Equal(
                (
                    "FOAM411",
                    $"'Items.Load({id})' requires 'Authorized' on its result before 'Operation' succeeds. "
                        + $"The successful path 'select a' at line {line} does not establish it. "
                        + "Pass the result to a check that proves 'Authorized'."
                        + advice
                        + " Do not remove the condition from 'Example.Items.Load'."
                        + DiagnosticMessages.Docs("FOAM411")),
                (error.Id, error.GetMessage()));
        }
    }

    [Fact]
    public async Task Analyze_Should_ShortenThePath_When_AnOrNullExpressionIsLong()
    {
        // arrange
        const string load = "Items.Load(1 + 2 + 3 + 4 + 5 + 6 + 7 + 8 + 9 + 10 + 11 + 12 + 13 + 14 + 15 + 16 + 17)";
        const string path = $"Operators.OrNull({load})";
        var test = Create("Item?", path);

        // act
        var run = test.Run();
        var error = Assert.Single(await run.AnalyzeAsync());

        // assert
        Assert.Equal("FOAM411", error.Id);
        Assert.Equal(path, Text(run, Assert.Single(error.AdditionalLocations)));
        var line = error.Location.GetLineSpan().StartLinePosition.Line + 1;
        Assert.Equal(
            $"'{load}' requires 'Authorized' on its result before 'Operation' succeeds. "
                + "The successful path 'Operators.OrNull(Items.Load(1 + 2 + 3 + 4 + 5 + 6 + 7 + 8 + 9 + 10"
                + $" + 11 + 12...' at line {line} does not establish it. "
                + "Pass the result to a check that proves 'Authorized'."
                + ForwardOperation
                + " Do not remove the condition from 'Example.Items.Load'."
                + DiagnosticMessages.Docs("FOAM411"),
            error.GetMessage());
    }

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
