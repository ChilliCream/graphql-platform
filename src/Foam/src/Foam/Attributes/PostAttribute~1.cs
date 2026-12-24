namespace Foam;

/// <summary>
/// Establishes a fact on an input or on the returned value after success.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = true)]
public sealed class PostAttribute<T> : Attribute;
