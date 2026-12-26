using System.Collections.Immutable;

namespace Foam.Testing;

/// <summary>
/// Describes differences between the original plan and the other plan.
/// </summary>
public sealed class PlanParityReport
{
    internal PlanParityReport(bool hasCompiledRoot, ImmutableArray<PlanParityDifference> differences)
    {
        HasCompiledRoot = hasCompiledRoot;
        Differences = differences;
    }

    /// <summary>
    /// Gets whether the original plan had a method at its root. Linked plans can have methods
    /// even when this is false.
    /// </summary>
    public bool HasCompiledRoot { get; }

    /// <summary>
    /// Gets the reported differences, with the original observation before the other one.
    /// </summary>
    public ImmutableArray<PlanParityDifference> Differences { get; }

    /// <summary>
    /// Throws an <see cref="InvalidOperationException"/> if the two runs differ.
    /// </summary>
    public void EnsureEquivalent()
    {
        if (!Differences.IsEmpty)
        {
            throw new InvalidOperationException(string.Join(Environment.NewLine, Differences));
        }
    }
}
