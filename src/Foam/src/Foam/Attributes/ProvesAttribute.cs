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
}
