namespace Foam.Tests.PlanExplanation;

internal sealed class CopyPreparedValues : PlanVisitor
{
    protected override PlanNode VisitOk<TRoot, TResult>(OkNode<TRoot, TResult> node)
        => node.Compute is { } compute ? PlanNode.Ok(compute, node.Location, node.ParametersRead) : base.VisitOk(node);
}
