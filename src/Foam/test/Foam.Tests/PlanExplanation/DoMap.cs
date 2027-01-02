namespace Foam.Tests.PlanExplanation;

[StepContract(typeof(Busy))]
internal sealed record DoMap(int Id) : IStep<int>
{
    internal static Plan<DoMap, int> Plan { get; } = BuildPlan();

    IPlan<int> IStep<int>.Plan => Plan;

    private static Plan<DoMap, int> BuildPlan()
    {
        var v = PlanNode.Parameter<int>("v");
        var n = PlanNode.Parameter<int>("n");
        var c = PlanNode.Parameter<int>("c");
        var source =
            PlanNode.CallAsync<DoMap, ValueSteps.Compute, int>(
                static (ref step, _) => ValueSteps.Compute(step.Id),
                contract: CallContract.Empty);
        var action = PlanNode.Map(
            PlanNode.CallAsync<DoMap, ValueSteps.Hold, int>(
                (ref _, scope) => ValueSteps.Hold(scope.Get(v)),
                [v],
                CallContract.Empty,
                [typeof(Busy)]),
            PlanNode.Lambda(n, PlanNode.Ok<DoMap, int>((ref _, scope) => scope.Get(n) + 1, parametersRead: [n])));
        var body =
            PlanNode.CallAsync<DoMap, ValueSteps.Hold, int>(
                (ref _, scope) => ValueSteps.Hold(scope.Get(c) - 9),
                [c],
                CallContract.Empty,
                [typeof(Busy)]);
        return new(
            PlanNode.Then(
                PlanNode.Do(source, PlanNode.Lambda(v, action)),
                PlanNode.Lambda(c, (PlanNode<DoMap, int>)body)));
    }
}
