using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

internal sealed record PlanNodeEmissionDraftInfo(PlanNodeEmissionInfo Output, EquatableArray<PlanNodeLinkInfo> Links)
{
    public PlanNodeEmissionInfo Bind(
        EquatableArray<StepIdentityInfo> unavailable,
        EquatableArray<StepIdentityInfo> unreported)
    {
        foreach (var link in Links)
        {
            if (unreported.Contains(link.Callee))
            {
                return Output with { Text = null, Rejection = new("callee has no liftable plan", link.Location) };
            }
        }
        return Links.Any(link => unavailable.Contains(link.Callee))
            ? Output with { Text = null, IsBlockedByReportedError = true }
            : Output;
    }
}
