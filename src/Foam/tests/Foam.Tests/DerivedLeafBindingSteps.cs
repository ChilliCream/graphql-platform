using static Foam.Flow;

namespace Foam.Tests.DerivedLeafBindingScenarios;

[Step]
internal partial record ReadNumber(int Value)
{
    private async ValueTask<Result<int>> Execute(StepContext context) => Ok(await ReadAsync(context));

    protected virtual async ValueTask<int> ReadAsync(StepContext context)
    {
        await Task.Yield();
        return Value;
    }
}

internal record DecliningNumber(int Value) : ReadNumber(Value), IStep<int>
{
    private static readonly Plan<DecliningNumber, int> s_plan = new(
        PlanNode.LeafAsync<DecliningNumber, int>(
            static (ref step, context) => new(step.Decline(context)),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    ValueTask<Result<int>> IStep<int>.RunAsync(StepContext context) => new(Decline(context));

    private Result<int> Decline(StepContext context) => Error(new DeclinedNumber(Value));
}

internal sealed record ReadNestedNumber(int Value) : DecliningNumber(Value)
{
    protected override async ValueTask<int> ReadAsync(StepContext context)
    {
        ReadNumber child = new DecliningNumber(Value);
        var result = await context.InvokeAsync(child);
        return result.IsOk ? result.Value : -Value;
    }
}

internal sealed record DeclinedNumber(int Value);
