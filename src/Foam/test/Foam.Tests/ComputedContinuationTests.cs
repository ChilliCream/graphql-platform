namespace Foam.Tests;

public class ComputedContinuationTests
{
    [Fact]
    public async Task Run_Should_PassTheComputedValue_When_AStepFollowsALetOrMap()
    {
        // arrange
        var query = new ComputedQuery();
        var map = new ComputedMap();

        // act
        var queryResult = await query.RunAsync(default);
        var mapResult = await map.RunAsync(default);

        // assert
        Assert.Equal(3, queryResult.Value);
        Assert.Equal(3, mapResult.Value);
        Assert.Equal(3, (await StepRuntime.Default.RunAsync(ComputedQuery.Plan, query, default)).Value);
        Assert.Equal(3, (await StepRuntime.Default.RunAsync(ComputedMap.Plan, map, default)).Value);
    }
}

internal static partial class ContinuationSteps
{
    [Step]
    internal partial record EchoComputedNumber(int Number)
    {
        private int Execute() => Number;
    }
}

[Step]
internal partial record ComputedQuery
{
    private IStep<int> Execute()
        => from x in ContinuationSteps.EchoComputedNumber(1)
           let y = x + 2
           from z in ContinuationSteps.EchoComputedNumber(y)
           select z;
}

[Step]
internal partial record ComputedMap
{
    private IStep<int> Execute()
        => ContinuationSteps.EchoComputedNumber(1).Map(x => x + 2).Then(y => ContinuationSteps.EchoComputedNumber(y));
}
