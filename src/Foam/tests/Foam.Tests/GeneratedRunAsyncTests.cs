using Foam.Tests.FixedExecution;

namespace Foam.Tests;

public class GeneratedRunAsyncTests
{
    [Fact]
    public async Task RunAsync_Should_ExecuteThePlanOnce_When_CalledOnAConcreteFactoryResult()
    {
        // arrange
        var probe = new ExecutionProbe();
        var context = default(StepContext);

        // act
        var result = await FixedExecution.Steps.FixedQuery(probe).RunAsync(context);

        // assert
        Assert.Equal(42, result.Value);
        Assert.Equal(
            ["build seed:0", "seed:0", "build check:7", "check:7", "build finish:7", "finish:7"],
            probe.Events);
    }
}
