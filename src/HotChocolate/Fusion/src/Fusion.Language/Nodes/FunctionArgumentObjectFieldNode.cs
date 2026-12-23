namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a field of a <see cref="FunctionArgumentObjectNode"/>, consisting of a name and a
/// function argument value.
/// </summary>
public sealed class FunctionArgumentObjectFieldNode : IFieldSelectionMapSyntaxNode
{
    public FunctionArgumentObjectFieldNode(NameNode name, IFunctionArgumentNode value)
        : this(null, name, value)
    {
    }

    public FunctionArgumentObjectFieldNode(
        Location? location,
        NameNode name,
        IFunctionArgumentNode value)
    {
        ArgumentNullException.ThrowIfNull(name);
        ArgumentNullException.ThrowIfNull(value);

        Location = location;
        Name = name;
        Value = value;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.FunctionArgumentObjectField;

    public Location? Location { get; }

    /// <summary>
    /// Gets the name of the field.
    /// </summary>
    public NameNode Name { get; }

    /// <summary>
    /// Gets the value of the field.
    /// </summary>
    public IFunctionArgumentNode Value { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Name;
        yield return Value;
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
