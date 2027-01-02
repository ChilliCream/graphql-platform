namespace Foam.Analyzers.Tests;

public sealed partial class ReferencedRequiredResultTests
{
    [Theory]
    [InlineData("Items.Load(Id).Do(item => new ManualFallback(Items.Check(item).Map(_ => item), item))", true)]
    [InlineData(
        "Items.Load(Id).Do(item => new ManualFallback(Items.Load(Id).Do(x => Items.Check(x))"
            + ".Then(_ => Items.Check(item)).Map(_ => item), item))",
        true)]
    [InlineData(
        "Items.Load(Id).Do(item => new ManualFallback(Items.Check(item).Map(_ => item), item)"
            + ".Then(_ => Items.Check(item)))",
        false)]
    public void Link_Should_KeepEntryChecks_When_AHandwrittenWrapperCanSkipChildSuccess(
        string body,
        bool uncheckedResult)
    {
        // arrange
        var library = Library(
            """
            [StepContract(RecoversChild = true, ReturnsChildValue = true)]
            public sealed record ManualFallback(IStep<Item> Child, Item Fallback) : IStep<Item>
            {
                private static readonly Plan<ManualFallback, Item> s_plan = new(
                    PlanNode.LeafAsync<ManualFallback, Item>(
                        static (ref step, context) => step.ExecuteAsync(context), CallContract.Empty, []));

                IPlan<Item> IStep<Item>.Plan => s_plan;

                private async System.Threading.Tasks.ValueTask<Result<Item>> ExecuteAsync(StepContext context)
                {
                    if (Fallback.Id == 1)
                    {
                        return Ok(Fallback);
                    }

                    var result = await Child.RunAsync(context);
                    return result.IsOk ? result : Ok(Fallback);
                }
            }
            """);
        var test = Caller(Reference(library, metadata: true), body);

        // act
        var run = test.Run();

        // assert
        if (uncheckedResult)
        {
            AssertRequiredResult(run, "Authorized");
        }
        else
        {
            run.AssertValid();
        }
    }

    [Theory]
    [InlineData("new Many(Id).Then(all => ForEach(all, item => Items.Check(item)))", false)]
    [InlineData(
        "new Many(Id).Then(all => ForEach(System.Linq.Enumerable.Take(all, 1), item => Items.Check(item)))",
        true)]
    [InlineData("new Many(Id).Then(all => new CheckMany(all))", false)]
    [InlineData("ForEach(new[] { Id }, id => Items.Load(id)).Then(all => new CheckMany(all))", false)]
    [InlineData(
        "Items.Load(Id).Then(item => ForEach(new[] { Id }, _ => Ok(item)).Then(all => new CheckMany(all)))",
        true)]
    public void Link_Should_UseTheSameCollectionChecks_When_TheLookupOrProofIsReferenced(
        string body,
        bool uncheckedResult)
    {
        // arrange
        var library = Library(
            """
            [Step]
            public sealed partial record Many(int Id)
            {
                [return: Requires<Authorized>]
                private IStep<System.Collections.Immutable.ImmutableArray<Item>> Execute()
                    => ForEach(new[] { Id }, id => Items.Load(id));
            }

            [Step]
            public sealed partial record CheckMany([Proves<Authorized>] System.Collections.Immutable.ImmutableArray<Item> Items)
            {
                private Unit Execute() => default;
            }
            """);
        var test = Caller(Reference(library, metadata: true), body + ".Map(_ => new Item(Id))");

        // act
        var run = test.Run();

        // assert
        if (uncheckedResult)
        {
            AssertRequiredResult(run, "Authorized");
        }
        else
        {
            run.AssertValid();
        }
    }
}
