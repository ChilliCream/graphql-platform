using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// A node as analysis left it, with its place in the plan and the children that it has there.
/// </summary>
internal readonly record struct AnalyzedNodeInfo(
    PlanOperationInfo Node,
    string Address,
    EquatableArray<PlanOperationInfo> Children);
