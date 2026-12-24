using System.Collections.Immutable;

namespace Foam.Testing;

internal sealed class FailStepVisitor(StepSelector select, Failure failure) : SelectedCallVisitor(select)
{
    protected override PlanNode<TRoot, TResult> RewriteCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        var error = GetFailure(typeof(TStep), node.DeclaredErrors);
        return PlanNode.Fail<TRoot, TResult>((ref _, _) => error, node.Location);
    }

    protected override PlanNode<TRoot, TResult> RewriteRuntimeMatch<TRoot, TResult>(
        PlanNode<TRoot, TResult> original,
        Type runtimeType,
        ImmutableArray<Type> declaredErrors)
        => PlanNode.Fail<TRoot, TResult>((ref _, _) => GetFailure(runtimeType, declaredErrors), original.Location);

    private Failure GetFailure(Type stepType, ImmutableArray<Type> declaredErrors)
        => declaredErrors.Contains(failure.Type) ? failure : throw ThrowHelper.UndeclaredError(stepType, failure.Type);
}
