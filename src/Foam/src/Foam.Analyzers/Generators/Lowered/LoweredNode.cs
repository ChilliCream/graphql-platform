using System.Globalization;

namespace Foam.Analyzers.Generators;

/// <summary>
/// A run-time node of a lowered plan, printed as one local of the method that builds the plan.
/// </summary>
internal abstract record LoweredNode
{
    // Nodes are numbered in the order lowering creates them, which is the order they are printed in.
    public int Index { get; init; }

    public string Name => "node" + Index.ToString(CultureInfo.InvariantCulture);

    public abstract T Accept<T>(LoweredVisitor<T> visitor);
}
