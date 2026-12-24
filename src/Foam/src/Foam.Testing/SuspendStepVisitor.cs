using System.Collections.Immutable;

namespace Foam.Testing;

internal sealed class SuspendStepVisitor(StepSelector select, StepGate gate) : SelectedCallVisitor(select)
{
    protected override PlanNode<TRoot, TResult> RewriteCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        => GateCall(VisitCallPlan(node));

    protected override PlanNode<TRoot, TResult> RewriteRuntimeMatch<TRoot, TResult>(
        PlanNode<TRoot, TResult> original,
        Type runtimeType,
        ImmutableArray<Type> declaredErrors)
        => GateCall(original);

    private PlanNode<TRoot, TResult> GateCall<TRoot, TResult>(PlanNode<TRoot, TResult> node)
    {
        var invoke = PlanNode.Invoke(node, node.Location);
        var parameter = PlanNode.Parameter<IStep<TResult>>("step", node.Location);
        var run =
            PlanNode.CallAsync<TRoot, GatedStep<TResult>, TResult>(
                (ref _, scope) => new(scope.Get(parameter), gate),
                [parameter],
                location: node.Location);
        return PlanNode.Then(invoke, PlanNode.Lambda(parameter, run), node.Location);
    }
}
