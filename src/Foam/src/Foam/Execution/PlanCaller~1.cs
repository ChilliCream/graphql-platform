namespace Foam;

internal static class PlanCaller<T>
{
    // A link to a private method supplies its closed operation type, including the type arguments of a wrapper.
    internal static Type Type { get; set; } = typeof(T);
}
