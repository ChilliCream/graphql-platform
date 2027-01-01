namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedRequiredResultTests
{
    [Fact]
    public void Link_Should_ReportOneMissingCheck_When_AReferencedWrapperRequiresTheSameCheck()
    {
        // arrange
        var library = Library(
            """
            [Step]
            public sealed partial record ForwardChild(IStep<Item> Child)
            {
                [return: Requires<Authorized>]
                private IStep<Item> Execute() => Child;
            }
            """);
        var test = Caller(Reference(library, metadata: true), "new ForwardChild(Items.Load(Id))");

        // act
        var error = Assert.Single(test.Run().GeneratorDiagnostics);

        // assert
        Assert.Equal("FOAM411", error.Id);
        var line = error.Location.GetLineSpan().StartLinePosition.Line + 1;
        Assert.Equal(
            "'Items.Load(Id)' requires 'Authorized' on its result before 'Run' succeeds. "
                + $"The successful path 'new ForwardChild(Items.Load(Id))' at line {line} does not establish it. "
                + "Pass the result to a check that proves 'Authorized'. "
                + "To leave the check to the caller, write '[return: Requires<Authorized>]' on 'Execute' of 'Run'. "
                + "Do not remove the condition from 'Library.Items.Load'."
                + DiagnosticMessages.Docs("FOAM411"),
            error.GetMessage());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Link_Should_UseTheDeclaredChildIdentity_When_AHandwrittenWrapperRecovers(bool returnsChildValue)
    {
        // arrange
        var metadata = returnsChildValue ? ", ReturnsChildValue = true" : "";
        var library = Library(
            $$"""
            [StepContract(RecoversChild = true{{metadata}})]
            public sealed record ManualOr(IStep<Item> Child, Item Fallback) : IStep<Item>
            {
                private static readonly Plan<ManualOr, Item> s_plan = new(
                    PlanNode.LeafAsync<ManualOr, Item>(
                        static (ref step, context) => step.ExecuteAsync(context), CallContract.Empty, []));

                IPlan<Item> IStep<Item>.Plan => s_plan;

                private async System.Threading.Tasks.ValueTask<Result<Item>> ExecuteAsync(StepContext context)
                {
                    var result = await Child.RunAsync(context);
                    return result.IsOk ? result : Ok(Fallback);
                }
            }
            """);
        var test = Caller(
            Reference(library, metadata: true),
            "new ManualOr(Items.Load(Id), new Item(0)).Do(item => Items.Check(item))");

        // act
        var run = test.Run();

        // assert
        if (returnsChildValue)
        {
            run.AssertValid();
        }
        else
        {
            AssertRequiredResult(run, "Authorized");
        }
    }

    [Theory]
    [InlineData("Or", 5, true)]
    [InlineData("OrNull`1", 1, true)]
    [InlineData("Pass", 5, false)]
    [InlineData("Replace", 1, false)]
    [InlineData("Load", 1, false)]
    public void Generate_Should_EmitChildReturnMetadata_When_PreservationDoesNotAlreadyDescribeIt(
        string wrapper,
        int constructorArguments,
        bool expected)
    {
        // arrange
        var library = Library();

        // act
        var contract = library
            .Output.GetTypeByMetadataName("Library.Items+" + wrapper)!
            .GetAttributes()
            .Single(static attribute => attribute.AttributeClass?.Name == "StepContractAttribute");

        // assert
        Assert.Equal(constructorArguments, contract.ConstructorArguments.Length);
        Assert.Equal(
            expected ? [true] : [],
            contract
                .NamedArguments.Where(static argument => argument.Key == "ReturnsChildValue")
                .Select(static argument => argument.Value.Value));
    }
}
