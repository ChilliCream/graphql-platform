namespace Foam;

internal sealed class PlanExplainVariables : PlanVisitor
{
    private readonly HashSet<string> _names = [with(StringComparer.Ordinal)];
    private readonly HashSet<PlanNode> _seen = [with(ReferenceEqualityComparer.Instance)];
    private readonly Stack<PlanNode> _pending = new();

    internal HashSet<string> GetNames(PlanNode root)
    {
        Visit(root);
        while (_pending.TryPop(out var node))
        {
            node.Accept(this);
        }

        return _names;
    }

    public override PlanNode Visit(PlanNode node)
    {
        if (_seen.Add(node))
        {
            _pending.Push(node);
        }

        return node;
    }

    protected internal override PlanNode VisitParameter(ParameterNode node)
    {
        _names.Add(node.Name);
        return node;
    }

    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        // A concrete link can read the caller's variables; a shared link has its own scope.
        if (node is CompositionCallNode<TRoot, TStep, TResult> { RewrittenPlan: { } callee })
        {
            Visit(callee);
        }

        return node;
    }
}
