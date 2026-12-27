using Foam.Analyzers.Helpers;

namespace Foam.Analyzers.Models;

/// <summary>
/// The steps of a test project that get a method <c>Assume</c>.
/// </summary>
/// <param name="ExternAliases">The aliases that the extensions use.</param>
/// <param name="Members">The steps whose record gets the method, sorted by namespace and name.</param>
/// <param name="Extensions">The types that get an extension method, sorted by name.</param>
/// <param name="DeclaresEmbeddedAttribute">Whether the project declares the attribute that hides the class.</param>
internal sealed record AssumptionInfo(
    EquatableArray<string> ExternAliases,
    EquatableArray<GuardedStepInfo> Members,
    EquatableArray<string> Extensions,
    bool DeclaresEmbeddedAttribute);
