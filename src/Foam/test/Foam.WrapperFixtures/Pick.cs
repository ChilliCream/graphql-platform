namespace Foam.WrapperFixtures;

[StepContract([])]
public readonly record struct Pick<T>(IStep<T> Primary, IStep<T> Label) : IStep<T>
{
    public static Plan<Pick<T>, T> Plan { get; } = new(
        PlanNode.CallAsync<Pick<T>, IStep<T>, T>(static (ref step, _) => step.Primary,
            contract: new() { DispatchedChildInput = 0 }));

    public static PlanNode<Pick<T>, T> __FoamSharedPlan => Plan.Root;

    IPlan<T> IStep<T>.Plan => Plan;
}
