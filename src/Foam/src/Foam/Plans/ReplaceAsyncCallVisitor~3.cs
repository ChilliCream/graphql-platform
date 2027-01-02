namespace Foam;

internal sealed class ReplaceAsyncCallVisitor<TTarget, TReplacement, TValue>(Func<TTarget, TReplacement> convert)
    : PlanVisitor where TTarget : IStep<TValue> where TReplacement : IStep<TValue>
{
    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        if (node is not CallNode<TRoot, TTarget, TValue> call)
        {
            return base.VisitCall(node);
        }

        var create = call.Create;
        return PlanNode.CallAsync<TRoot, TReplacement, TValue>(
            (ref TRoot root, Scope scope) => convert(create(ref root, scope)),
            call.ParametersRead,
            location: call.Location);
    }
}
