namespace Foam.WrapperFixtures;

[StepContract([])]
public readonly record struct ParamsChild(IStep<int> Child, int[] Tags) : IStep<int>
{
    public static Plan<ParamsChild, int> Plan { get; } = new(
        PlanNode.CallAsync<ParamsChild, IStep<int>, int>(static (ref step, _) => step.Child,
            contract: new() { DispatchedChildInput = 0 }));

    public static PlanNode<ParamsChild, int> __FoamSharedPlan => Plan.Root;

    IPlan<int> IStep<int>.Plan => Plan;
}
