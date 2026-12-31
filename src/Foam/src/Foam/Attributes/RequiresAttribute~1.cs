namespace Foam;

/// <summary>
/// Requires a fact on an input value or an active scope around this step.
/// On a group class, requires the scope for every step nested in that class.
/// </summary>
[AttributeUsage(
    AttributeTargets.Parameter | AttributeTargets.Class | AttributeTargets.Struct,
    AllowMultiple = true,
    Inherited = false)]
public sealed class RequiresAttribute<T> : Attribute;
