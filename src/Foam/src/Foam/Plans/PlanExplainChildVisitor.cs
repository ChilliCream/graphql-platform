namespace Foam;

internal sealed class PlanExplainChildVisitor : PlanVisitor
{
    private PlanNode? _child;

    internal PlanNode? ReadChild(PlanNode source)
    {
        if (source.NodeType != PlanNodeType.Invoke)
        {
            return null;
        }

        source.Accept(this);
        return _child;
    }

    protected internal override PlanNode VisitInvoke<TRoot, TResult>(InvokeNode<TRoot, TResult> node)
    {
        _child = node.Child;
        return node;
    }
}
