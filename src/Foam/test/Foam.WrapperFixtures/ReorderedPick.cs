namespace Foam.WrapperFixtures;

[StepContract([])]
public readonly record struct ReorderedPick<T>(IStep<T> Label, IStep<T> Primary) : IStep<T>
{
    public static Plan<ReorderedPick<T>, T> Plan { get; } =
        new(
            PlanNode.CallAsync<ReorderedPick<T>, IStep<T>, T>(
                static (ref step, _) => step.Primary,
                contract: new() { DispatchedChildInput = 1 }));

    public static PlanNode<ReorderedPick<T>, T> __FoamSharedPlan => Plan.Root;

    IPlan<T> IStep<T>.Plan => Plan;
}
