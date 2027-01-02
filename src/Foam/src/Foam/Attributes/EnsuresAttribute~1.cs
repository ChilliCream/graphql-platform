namespace Foam;

/// <summary>
/// Establishes a fact on an input or on the returned value of a composition after success.
/// Foam verifies that the composition keeps this guarantee. A leaf declares <see cref="ProvesAttribute{T}"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = true)]
public sealed class EnsuresAttribute<T> : Attribute;
