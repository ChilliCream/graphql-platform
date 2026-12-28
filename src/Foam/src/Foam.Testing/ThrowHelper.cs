namespace Foam.Testing;

internal static class ThrowHelper
{
    public static InvalidOperationException StrippedRootStillCompiled()
        => new(FoamTestingResources.ThrowHelper_StrippedRootStillCompiled);

    public static InvalidOperationException PlanParityDifferences(IEnumerable<PlanParityDifference> differences)
        => new(string.Join(Environment.NewLine, differences));
}
