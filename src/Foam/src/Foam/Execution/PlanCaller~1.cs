namespace Foam;

internal static class PlanCaller<T>
{
    // A generated private plan names its closed operation before constructing its nodes.
    internal static Type Type { get; set; } = typeof(T);
}
