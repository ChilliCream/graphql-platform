namespace Foam;

/// <summary>
/// Requires a fact on an input value or an active scope around this step. On a private step method,
/// it requires an active scope around the call of that method.
/// </summary>
[AttributeUsage(
    AttributeTargets.Parameter | AttributeTargets.Class | AttributeTargets.Struct | AttributeTargets.Method,
    AllowMultiple = true,
    Inherited = false)]
public sealed class RequiresAttribute<T> : Attribute;
