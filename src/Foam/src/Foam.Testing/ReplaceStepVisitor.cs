using System.Collections.Immutable;

namespace Foam.Testing;

internal sealed class ReplaceStepVisitor<TValue>(StepSelector select, TValue value) : SelectedCallVisitor(select)
{
    protected override PlanNode<TRoot, TResult> RewriteCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
        => PlanNode.Ok<TRoot, TResult>(GetValue<TResult>(typeof(TStep)), node.Location);

    protected override PlanNode<TRoot, TResult> RewriteRuntimeMatch<TRoot, TResult>(
        PlanNode<TRoot, TResult> original,
        Type runtimeType,
        ImmutableArray<Type> declaredErrors)
        => PlanNode.Ok<TRoot, TResult>(GetValue<TResult>(runtimeType), original.Location);

    private TResult GetValue<TResult>(Type stepType)
        => typeof(TValue) == typeof(TResult)
            ? (TResult)(object?)value!
            : throw ThrowHelper.IncompatibleValue(stepType, typeof(TResult), typeof(TValue));
}
