namespace Foam.WrapperFixtures;

[StepContract([])]
public readonly record struct Tagged(IStep<int> Primary, IStep<int> Label) : IStep<int>
{
    public Tagged(IStep<int> label, IStep<int> primary, int tag) : this(primary, label) { }

    public static Plan<Tagged, int> Plan { get; } = new(
        PlanNode.CallAsync<Tagged, IStep<int>, int>(static (ref step, _) => step.Primary,
            contract: new() { DispatchedChildInput = 0 }));

    public static PlanNode<Tagged, int> __FoamSharedPlan => Plan.Root;

    IPlan<int> IStep<int>.Plan => Plan;
}
