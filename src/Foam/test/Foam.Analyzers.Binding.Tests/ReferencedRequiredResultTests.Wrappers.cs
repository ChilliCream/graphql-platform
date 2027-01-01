namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedRequiredResultTests
{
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
