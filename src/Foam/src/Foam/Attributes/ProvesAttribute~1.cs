namespace Foam;

/// <summary>
/// Establishes a fact that the code of this leaf checks, on an input or on the returned value, after success.
/// Foam trusts the leaf and does not verify the check.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = true)]
public sealed class ProvesAttribute<T> : Attribute
{
    /// <summary>
    /// The answer of the leaf that proves the fact. Only a leaf whose value is a <c>bool</c> can use it, on an input.
    /// The fact then holds where a conditional tests that answer directly. Without <c>When</c>, success proves the
    /// fact.
    /// </summary>
    public bool When { get; set; }
}
