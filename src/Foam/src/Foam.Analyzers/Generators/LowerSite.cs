namespace Foam.Analyzers.Generators;

/// <summary>
/// What lowering needs to know besides the operation: the type it produces and the slots it can read.
/// </summary>
internal readonly record struct LowerSite(string Type, IReadOnlyList<Slot> Scope);
