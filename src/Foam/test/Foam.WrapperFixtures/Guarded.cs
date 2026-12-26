namespace Foam.WrapperFixtures;

[StepContract([])]
public readonly record struct Guarded(IStep<int> Inner, IStep<int> Body) : IStep<int>
{
    public static Plan<Guarded, int> Plan { get; } = new(
        PlanNode.CallAsync<Guarded, IStep<int>, int>(static (ref step, _) => step.Inner,
            contract: new() { DispatchedChildInput = 0 }));

    public static PlanNode<Guarded, int> __FoamSharedPlan => Plan.Root;

    IPlan<int> IStep<int>.Plan => Plan;
}
