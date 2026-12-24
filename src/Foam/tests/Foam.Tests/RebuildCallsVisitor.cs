namespace Foam.Tests;

// Gives every call of a plan a new factory, so the whole plan is rewritten, and lists the steps that they construct.
internal sealed class RebuildCallsVisitor : PlanVisitor
{
    public List<IStep> Steps { get; } = [];

    protected override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        if (node.Plan is not null)
        {
            var rewritten = (CallNode<TRoot, TStep, TResult>)base.VisitCall(node);
            return rewritten.Update(Create, node.ParametersRead);
        }

        return PlanNode.CallAsync<TRoot, TStep, TResult>(
            Create,
            node.ParametersRead,
            node.Contract,
            node.DeclaredErrors,
            node.Location,
            node.CallNumber,
            node.IsSynchronous);

        TStep Create(ref TRoot root, Scope scope)
        {
            var step = node.Create(ref root, scope);
            Steps.Add(step);
            return step;
        }
    }
}
