namespace Foam.Tests;

public class NestedPlanScopeTests
{
    [Fact]
    public async Task RunAsync_Should_CarryScopeAcrossNestedPlans_When_AChildResolvesAProvidedResource()
    {
        // arrange
        IStep<int> step = new RepeatedSiteChoice();

        // act
        var result = await TestExecutor.ExecuteAsync(step, cancellationToken: TestContext.Current.CancellationToken);

        // assert
        Assert.Equal(83, result.Value);
    }
}
