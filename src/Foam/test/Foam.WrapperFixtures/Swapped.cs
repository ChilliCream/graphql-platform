namespace Foam.WrapperFixtures;

[StepContract([])]
public readonly record struct Swapped(IStep<int> Primary, IStep<int> Label) : IStep<int>
{
    public static Plan<Swapped, int> Plan { get; } = new(
        PlanNode.CallAsync<Swapped, IStep<int>, int>(static (ref step, _) => step.Primary,
            contract: new() { DispatchedChildInput = 0 }));

    public static PlanNode<Swapped, int> __FoamSharedPlan => Plan.Root;

    IPlan<int> IStep<int>.Plan => Plan;
}
