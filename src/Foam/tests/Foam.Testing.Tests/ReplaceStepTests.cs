namespace Foam.Testing.Tests;

public sealed class ReplaceStepTests
{
    [Fact]
    public async Task ReplaceStep_Should_ReplaceOnlyTheMatchingCall_When_ThePredicateSelectsByNodeIdentity()
    {
        // arrange
        var source = ReadNumber.Plan.Root;
        var request = new ReadTwice(7);
        var calls = new List<CallSite>();
        ReadTwice.Plan.ReplaceStep(call =>
        {
            if (call.StepType == typeof(ReadNumber))
            {
                calls.Add(call);
                return true;
            }

            return false;
        }, 0);
        Assert.Equal(2, calls.Count);

        // act
        var plan = ReadTwice.Plan.ReplaceStep(call => ReferenceEquals(call.Node, calls[0].Node), 20);
        var result = await StepRuntime.Default.ExecuteAsync(plan, request, default);

        // assert
        Assert.Equal(21, result.Value);
        Assert.Equal(8, (await StepRuntime.Default.ExecuteAsync(ReadTwice.Plan, request, default)).Value);
        Assert.Same(source, ReadNumber.Plan.Root);
    }

    [Fact]
    public async Task ReplaceStep_Should_ReturnTheValue_When_TheLeafIsReplacedByType()
    {
        // arrange
        var original = ReadNumber.Plan;

        // act
        var plan = original.ReplaceStep(StepSelector.OfType<ReadNumber>(), 15);

        // assert
        Assert.IsType<OkNode<ReadNumber, int>>(plan.Root);
        Assert.Equal(original.Root.Location, plan.Root.Location);
        Assert.Equal(15, (await StepRuntime.Default.ExecuteAsync(plan, new ReadNumber(-7), default)).Value);
    }

    [Theory]
    [InlineData(typeof(Lookup), "select")]
    [InlineData(typeof(ReadNumber), "value")]
    public void ReplaceStep_Should_RejectARewrite_When_TheSelectorOrValueIsIncompatible(Type step, string parameter)
    {
        // arrange
        var plan = ReadNumber.Plan;

        // act
        var error = Assert.Throws<ArgumentException>(() => plan.ReplaceStep(call => call.StepType == step, "text"));

        // assert
        Assert.Equal(parameter, error.ParamName);
    }
}
