using Foam.Analyzers.Helpers;
using Foam.Analyzers.Models;
using Microsoft.CodeAnalysis;

namespace Foam.Analyzers.Generators;

// Reuse a compilation only while the declaration surface and all the pending authored bodies match.
internal sealed record ForEachAnalysisInput(EquatableArray<DeclarationInfo> Plans, ForEachAnalysisContext Context);

internal sealed class ForEachAnalysisContext(Compilation compilation, DeclarationInspectionCache surface)
    : IEquatable<ForEachAnalysisContext>
{
    public Compilation Compilation { get; } = compilation;
    public DeclarationInspectionCache Surface { get; } = surface;

    // A consumer also compares its own plan; an unrelated body edit cannot change its bind.
    public bool Equals(ForEachAnalysisContext? other) => ReferenceEquals(Surface, other?.Surface);

    public override bool Equals(object? obj) => obj is ForEachAnalysisContext other && Equals(other);

    public override int GetHashCode() => Surface.GetHashCode();
}
