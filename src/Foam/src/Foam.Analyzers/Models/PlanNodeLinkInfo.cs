namespace Foam.Analyzers.Models;

internal readonly record struct PlanNodeLinkInfo(StepIdentityInfo Callee, LocationInfo Location);
