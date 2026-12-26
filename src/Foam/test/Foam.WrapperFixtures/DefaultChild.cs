namespace Foam.WrapperFixtures;

// A marker alone does not make a factory from another tool a Foam-generated factory.
[Step]
[StepContract([])]
public readonly record struct DefaultChild(IStep<int> Child, int Tag) : IStep<int>
{
    public static Plan<DefaultChild, int> Plan { get; } = new(
        PlanNode.CallAsync<DefaultChild, IStep<int>, int>(static (ref step, _) => step.Child,
            contract: new() { DispatchedChildInput = 0 }));

    public static PlanNode<DefaultChild, int> __FoamSharedPlan => Plan.Root;

    IPlan<int> IStep<int>.Plan => Plan;
}
