using Foam.Tests.DerivedLeafBindingScenarios;

namespace Foam.Tests;

public class DerivedLeafBindingTests
{
    [Fact]
    public async Task RunAsync_Should_HonorVirtualExecuteAndOrdinaryChildDispatch_When_TheLeafIsBound()
    {
        // arrange
        var plan = ReadNumber.Plan;
        // act
        var result = await StepRuntime.Default.RunAsync(plan, new ReadNestedNumber(8), default);

        // assert
        Assert.Equal(-8, result.Value);
    }
}
