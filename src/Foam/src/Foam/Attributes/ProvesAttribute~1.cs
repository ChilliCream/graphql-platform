namespace Foam;

/// <summary>
/// Establishes a fact that the code of this leaf checks, on an input or on the returned value, after success.
/// Foam trusts the leaf and does not verify the check.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = true)]
public sealed class ProvesAttribute<T> : Attribute;
