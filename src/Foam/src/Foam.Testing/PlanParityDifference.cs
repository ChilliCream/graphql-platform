namespace Foam.Testing;

/// <summary>
/// Describes one differing observation in a plan comparison.
/// </summary>
/// <param name="Path">The observation or nested member that differed.</param>
/// <param name="Original">The display value from the original run.</param>
/// <param name="Other">The display value from the other run.</param>
public sealed record PlanParityDifference(string Path, string? Original, string? Other)
{
    /// <inheritdoc />
    public override string ToString()
        => string.Format(FoamTestingResources.PlanParityDifference_ToString_Difference, Path, Original, Other);
}
