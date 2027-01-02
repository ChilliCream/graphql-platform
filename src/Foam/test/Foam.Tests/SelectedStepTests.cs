using static Foam.Flow;

namespace Foam.Tests;

public class SelectedStepTests
{
    [Fact]
    public async Task Run_Should_ReturnTheResultOfTheSelectedStep_When_SelectHoldsAStep()
    {
        // arrange
        var afterOne = new SelectStepAfterOneFrom();
        var afterTwo = new SelectStepAfterTwoFroms();
        var afterCheck = new SelectStepAfterWhere();

        // act
        var compiled = new[]
        {
            (await afterOne.RunAsync(default)).Value,
            (await afterTwo.RunAsync(default)).Value,
            (await afterCheck.RunAsync(default)).Value
        };
        var planned = new[]
        {
            (await StepRuntime.Default.RunAsync(SelectStepAfterOneFrom.Plan, afterOne, default)).Value,
            (await StepRuntime.Default.RunAsync(SelectStepAfterTwoFroms.Plan, afterTwo, default)).Value,
            (await StepRuntime.Default.RunAsync(SelectStepAfterWhere.Plan, afterCheck, default)).Value
        };

        // assert
        Assert.Equal([2, 3, 2], compiled);
        Assert.Equal([2, 3, 2], planned);
    }

    [Fact]
    public async Task Run_Should_ReturnTheErrorOfTheSelectedStep_When_ItFails()
    {
        // arrange
        var step = new SelectFailingStep();

        // act
        var compiled = await step.RunAsync(default);
        var planned = await StepRuntime.Default.RunAsync(SelectFailingStep.Plan, step, default);

        // assert
        Assert.Equal(typeof(SelectedStepFailed), compiled.Error.Type);
        Assert.Equal(typeof(SelectedStepFailed), planned.Error.Type);
    }
}

internal sealed record SelectedStepFailed;

internal static partial class SelectedNumbers
{
    [Step]
    internal partial record EchoSelectedNumber(int Number)
    {
        private int Execute() => Number;
    }

    [Step]
    internal partial record CheckSelectedNumber(int Number)
    {
        private Result<Unit> Execute() => Ok();
    }

    [Step]
    internal partial record FailSelectedNumber(int Number)
    {
        private Result<int> Execute() => Error(new SelectedStepFailed());
    }
}

[Step]
internal partial record SelectStepAfterOneFrom
{
    private IStep<int> Execute()
        => from x in SelectedNumbers.EchoSelectedNumber(1)
           select SelectedNumbers.EchoSelectedNumber(x + 1);
}

[Step]
internal partial record SelectStepAfterTwoFroms
{
    private IStep<int> Execute()
        => from x in SelectedNumbers.EchoSelectedNumber(1)
           from y in SelectedNumbers.EchoSelectedNumber(x + 1)
           select SelectedNumbers.EchoSelectedNumber(x + y);
}

[Step]
internal partial record SelectStepAfterWhere
{
    private IStep<int> Execute()
        => from x in SelectedNumbers.EchoSelectedNumber(1)
           where SelectedNumbers.CheckSelectedNumber(x)
           select SelectedNumbers.EchoSelectedNumber(x + 1);
}

[Step]
internal partial record SelectFailingStep
{
    private IStep<int> Execute()
        => from x in SelectedNumbers.EchoSelectedNumber(1)
           select SelectedNumbers.FailSelectedNumber(x);
}
