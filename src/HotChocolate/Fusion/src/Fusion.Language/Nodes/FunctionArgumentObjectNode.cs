using System.Collections.Immutable;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents an object in a function call argument that contains at least one field value that
/// is not a constant value, such as <c>{ min: $args.min }</c>. An object of constant values only
/// is an <see cref="ObjectValueNode"/>.
/// </summary>
public sealed class FunctionArgumentObjectNode : IFunctionArgumentNode
{
    public FunctionArgumentObjectNode(ImmutableArray<FunctionArgumentObjectFieldNode> fields)
        : this(null, fields)
    {
    }

    public FunctionArgumentObjectNode(
        Location? location,
        ImmutableArray<FunctionArgumentObjectFieldNode> fields)
    {
        Location = location;
        Fields = fields.IsDefault ? [] : fields;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.FunctionArgumentObject;

    public Location? Location { get; }

    /// <summary>
    /// Gets the fields of this object.
    /// </summary>
    public ImmutableArray<FunctionArgumentObjectFieldNode> Fields { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes() => Fields;

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
