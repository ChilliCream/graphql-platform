using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The steps of one assembly that the generated startup check reads, each sorted by qualified name, and the lists
/// of its referenced projects, sorted by assembly name.
/// </summary>
internal sealed record StepListInfo(
    string AssemblyName,
    bool DeclaresEmbeddedAttribute,
    EquatableArray<ReferencedStepListInfo> References,
    EquatableArray<StepListLeafInfo> Leaves,
    EquatableArray<string> Plans);
