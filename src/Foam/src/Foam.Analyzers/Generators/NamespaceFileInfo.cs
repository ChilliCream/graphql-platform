using System.Collections.Immutable;

namespace Foam.Analyzers.Generators;

/// <summary>
/// Stores the declarations and factory members selected for a generated namespace block.
/// </summary>
internal sealed record NamespaceFileInfo(
    string Name,
    ImmutableArray<StepFileInfo> Steps,
    ImmutableArray<StepFileInfo> Extensions);
