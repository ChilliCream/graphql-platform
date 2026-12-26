namespace Foam;

/// <summary>
/// Establishes the fact that a type parameter of this leaf names, on an input or on the returned value, after success.
/// The call decides which fact that is. Foam trusts the leaf and does not verify the check.
/// </summary>
/// <param name="typeParameter">The name of the type parameter, written as <c>nameof(T)</c>.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = true)]
public sealed class ProvesAttribute(string typeParameter) : Attribute
{
    /// <summary>
    /// The name of the type parameter whose type argument is the fact.
    /// </summary>
    public string TypeParameter { get; } = typeParameter;

    /// <summary>
    /// The answer of the leaf that proves the fact. Only a leaf whose value is a <c>bool</c> can use it, on an input.
    /// The fact then holds in the branch of a conditional that needs this answer. The condition is the answer, or it
    /// combines the answer with <c>&amp;&amp;</c>, <c>||</c> and <c>!</c>. Without <c>When</c>, success proves the
    /// fact.
    /// </summary>
    public bool When { get; set; }
}
