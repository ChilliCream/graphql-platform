namespace Foam;

internal sealed class PlanExplainDeferred(PlanNode child)
{
    public PlanNode Child { get; } = child;

    public bool IsShown { get; set; }
}
