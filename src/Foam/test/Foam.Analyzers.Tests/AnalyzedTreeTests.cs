namespace Foam.Analyzers.Tests;

public sealed class AnalyzedTreeTests
{
    [Theory]
    [InlineData("new Read(Id).Then(value => Flow.Ok(value + 1))", "Bind(value)[Call(Read):global::System.Int32, Ok]")]
    [InlineData(
        "from value in new Read(Id) let doubled = value * 2 select doubled",
        "Sequence[From(value):global::System.Int32[Call(Read):global::System.Int32], Let(doubled), Select]")]
    [InlineData(
        "new Observe<int>(new Read(Id))",
        "Wrapper(Observe):global::System.Int32#0[Call(Read):global::System.Int32]")]
    [InlineData(
        "Flow.Using(new Open(), lease => Flow.Ok(lease.Id), lease => Flow.Ok())",
        "Using(lease)[Call(Open):global::Lease, Ok, Ok:global::Foam.Unit]")]
    [InlineData("Flow.Using(new Open(), lease => Flow.Ok(lease.Id))", "Using(lease)[Call(Open):global::Lease, Ok]")]
    public void Link_Should_ReturnTheTreeOfTheComposition_When_ItIsAnalyzed(string composition, string expected)
    {
        // act
        var outline = AnalyzedPlans.Outline(composition);

        // assert
        Assert.Equal(expected, outline);
    }
}
