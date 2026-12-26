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
    /// The fact then holds in the branch of a conditional that needs this answer. The condition is the answer, or it
    /// combines the answer with <c>&amp;&amp;</c>, <c>||</c> and <c>!</c>. Without <c>When</c>, success proves the
    /// fact.
    /// </summary>
    public bool When { get; set; }
}
