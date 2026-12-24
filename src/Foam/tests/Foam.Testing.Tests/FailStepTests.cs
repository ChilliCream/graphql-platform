namespace Foam.Testing.Tests;

public sealed class FailStepTests
{
    [Fact]
    public async Task FailStep_Should_InjectADeclaredError_When_ASelectedLeafRuns()
    {
        // arrange
        var error = new Missing(42);
        var request = new ReadNumber(7);

        // act
        var plan = ReadNumber.Plan.FailStep(StepSelector.OfType<ReadNumber>(), error);
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.IsType<FailNode<ReadNumber, int>>(plan.Root);
        Assert.Equal(ReadNumber.Plan.Root.Location, plan.Root.Location);
        Assert.Equal(typeof(Missing), result.Error.Type);
        Assert.Same(error, result.Error.Value);
        Assert.Equal(7, (await StepRuntime.Default.ExecuteAsync(ReadNumber.Plan, request, default)).Value);
    }

    [Fact]
    public async Task FailStep_Should_ReachRecovery_When_TheSelectedCallIsInALinkedPlan()
    {
        // arrange
        var request = new ReadTwice(7);

        // act
        var plan = ReadTwice.Plan.FailStep(
            call => call.StepType == typeof(ReadNumber)
                && call.Location?.Path.EndsWith("Lookup.cs", StringComparison.Ordinal) == true,
            new Missing(42));

        // assert
        Assert.Equal(142, (await StepRuntime.Default.ExecuteAsync(plan, request, default)).Value);
        Assert.Equal(8, (await StepRuntime.Default.ExecuteAsync(ReadTwice.Plan, request, default)).Value);
    }

    [Fact]
    public void FailStep_Should_RejectAnError_When_TheSelectedCallDoesNotDeclareIt()
    {
        // arrange
        var plan = ReadNumber.Plan;

        // act
        var error = Assert.Throws<ArgumentException>(() => plan.FailStep(StepSelector.OfType<ReadNumber>(), 42));

        // assert
        Assert.Equal("error", error.ParamName);
    }
}
