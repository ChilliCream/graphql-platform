namespace Foam.WrapperFixtures;

internal sealed class NeedsWrapperService : IStep<int>
{
    private static readonly Plan<NeedsWrapperService, int> s_plan = new(
        PlanNode.LeafAsync<NeedsWrapperService, int>(
            static (ref step, context) => step.Execute(context),
            CallContract.Empty,
            []));

    IPlan<int> IStep<int>.Plan => s_plan;

    private ValueTask<Result<int>> Execute(StepContext context)
    {
        _ = context.Get<WrapperService>();
        return ValueTask.FromResult(Flow.Ok(42));
    }
}
