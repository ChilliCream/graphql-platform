namespace Foam;

// Finds where a composition writes a call. Calls that only the run can tell apart have no number: they have a location
// only when the composition has one of them.
internal sealed class CallLocationVisitor(Type stepType, int number) : PlanVisitor
{
    private readonly HashSet<PlanNode> _seen = [with(ReferenceEqualityComparer.Instance)];
    private readonly HashSet<SourceLocation?> _found = [];

    public SourceLocation? Find(PlanNode composition)
    {
        Visit(composition);
        return _found.Count == 1 ? _found.Single() : null;
    }

    public override PlanNode Visit(PlanNode node) => _seen.Add(node) ? node.Accept(this) : node;

    // Only private methods share their caller's call numbers.
    protected internal override PlanNode VisitCall<TRoot, TStep, TResult>(CallNode<TRoot, TStep, TResult> node)
    {
        if (node.IsPrivateComposition && node.Plan is { } body)
        {
            Visit(body);
        }
        else if (node.CallNumber == number
            && node.KnownStepType?.IsAssignableFrom(stepType) != false)
        {
            _found.Add(node.RunLocation);
        }

        return node;
    }
}
