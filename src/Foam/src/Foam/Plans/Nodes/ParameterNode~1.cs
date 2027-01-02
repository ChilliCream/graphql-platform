namespace Foam;

/// <summary>
/// Identifies a variable whose value is of type <typeparamref name="T"/>.
/// </summary>
public sealed class ParameterNode<T> : ParameterNode
{
    internal ParameterNode(string name, SourceLocation? location) : base(name, location) { }

    /// <summary>
    /// Gets the type of the variable's value.
    /// </summary>
    public override Type Type => typeof(T);
}
