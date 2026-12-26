namespace Foam;

internal sealed class RemoveCompiledMethodsVisitor : PlanVisitor
{
    private readonly Lock _gate = new();
    private readonly Dictionary<PlanNode, PlanNode> _stripped = [with(ReferenceEqualityComparer.Instance)];

    internal PlanNode<TRoot, TResult> Strip<TRoot, TResult>(PlanNode<TRoot, TResult> root)
    {
        lock (_gate)
        {
            return VisitAndConvert(root);
        }
    }

    public override PlanNode Visit(PlanNode node)
    {
        if (!_stripped.TryGetValue(node, out var stripped))
        {
            stripped = base.Visit(node).WithoutCompiledMethod();
            _stripped.Add(node, stripped);
        }

        return stripped;
    }

    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        // The same factory still reads the same construction, which may itself have been stripped.
        var childArgument =
            node.ChildArgument is { } child && _stripped.TryGetValue(child.Construction, out var construction)
                ? (child.Index, child.Child, construction)
                : node.ChildArgument;

        if (node is RecursiveCallNode<TRoot, TStep, TResult> recursive)
        {
            return new RecursiveCallNode<TRoot, TStep, TResult>(
                node.Create,
                () => Strip(recursive.Plan),
                node.ParametersRead,
                node.Contract,
                node.DeclaredErrors,
                node.Location)
            {
                ChildArgument = childArgument,
                ForwardedChildInput = node.ForwardedChildInput,
                CallNumber = node.CallNumber
            };
        }

        if (node is not CompositionCallNode<TRoot, TStep, TResult> composition)
        {
            return node;
        }

        // Shared links stay lazy and reuse the stripped callee when followed.
        return composition.HasSharedPlan
            ? new CompositionCallNode<TRoot, TStep, TResult>(
                node.Create,
                () => Strip(composition.Plan),
                node.ParametersRead,
                node.Contract,
                node.DeclaredErrors,
                node.Location)
            {
                ChildArgument = childArgument,
                ForwardedChildInput = node.ForwardedChildInput,
                CallNumber = node.CallNumber
            }
            : new CompositionCallNode<TRoot, TStep, TResult>(
                node.Create,
                VisitAndConvert(composition.Plan),
                node.ParametersRead,
                node.Contract,
                node.DeclaredErrors,
                node.Location)
            {
                ChildArgument = childArgument,
                ForwardedChildInput = node.ForwardedChildInput,
                CallNumber = node.CallNumber
            };
    }
}
