using Foam.Analyzers.Binding;
using Foam.Analyzers.Models;

namespace Foam.Analyzers.Analysis;

// Only recursive analysis needs per-call success facts, so keep them off the ordinary walk state.
internal sealed class RecursivePlanAnalysisState(
    BoundPlan plan,
    CancellationToken cancellationToken,
    RecursiveAnalysisContext context,
    bool childCannotSucceed) : PlanAnalysisState(plan, cancellationToken)
{
    public RecursiveAnalysisContext Context { get; } = context;

    public bool ChildCannotSucceed { get; } = childCannotSucceed;
}
