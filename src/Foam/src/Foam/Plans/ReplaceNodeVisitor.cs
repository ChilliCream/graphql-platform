namespace Foam;

internal sealed class ReplaceNodeVisitor(PlanNode target, PlanNode replacement) : PlanVisitor
{
    public bool Found { get; private set; }

    public override PlanNode Visit(PlanNode node)
    {
        if (ReferenceEquals(node, target))
        {
            Found = true;
            return replacement;
        }

        return base.Visit(node);
    }
}
