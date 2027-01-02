using Foam.Analyzers.Models;

namespace Foam.Analyzers.Helpers;

/// <summary>
/// An operation of a composition, the kind it has in a plan and the questions that sites ask about it.
/// </summary>
internal readonly record struct CompositionOperation(
    string Name,
    PlanOperationKind Kind,
    CompositionOperationFlags Flags);
