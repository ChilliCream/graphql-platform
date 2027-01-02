namespace Foam;

/// <summary>
/// Requires the fact that a type parameter of the step names. The call decides which fact that is.
/// </summary>
/// <param name="typeParameter">The name of the type parameter, written as <c>nameof(T)</c>.</param>
[AttributeUsage(AttributeTargets.Parameter, AllowMultiple = true)]
public sealed class RequiresAttribute(string typeParameter) : Attribute
{
    /// <summary>
    /// The name of the type parameter whose type argument is the fact.
    /// </summary>
    public string TypeParameter { get; } = typeParameter;
}
