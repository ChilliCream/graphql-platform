namespace Foam;

/// <summary>
/// Establishes a fact that the code of this leaf checks, on an input or on the returned value, after success.
/// On an input of a method that returns <c>bool</c> and is no step, the answer <c>true</c> establishes the fact.
/// Foam trusts the leaf or the method and does not verify the check.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.ReturnValue, AllowMultiple = true)]
public sealed class ProvesAttribute<T> : Attribute
{
    /// <summary>
    /// The answer of the leaf that proves the fact. Only a leaf whose value is a <c>bool</c> can use it, on an input.
    /// An input of a method that is no step cannot use it, because only the answer <c>true</c> counts there.
    /// The fact then holds in the branch of a conditional that needs this answer. The condition is the answer, or it
    /// combines the answer with <c>&amp;&amp;</c>, <c>||</c> and <c>!</c>. Without <c>When</c>, the success of the
    /// leaf proves the fact.
    /// </summary>
    public bool When { get; set; }
}
