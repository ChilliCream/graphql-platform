using System.Collections.Immutable;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a list in a function call argument that contains at least one item that is not a
/// constant value, such as <c>[$args.min, 10]</c>. A list of constant values only is a
/// <see cref="ListValueNode"/>.
/// </summary>
public sealed class FunctionArgumentListNode : IFunctionArgumentNode
{
    public FunctionArgumentListNode(ImmutableArray<IFunctionArgumentNode> items)
        : this(null, items)
    {
    }

    public FunctionArgumentListNode(Location? location, ImmutableArray<IFunctionArgumentNode> items)
    {
        Location = location;
        Items = items.IsDefault ? [] : items;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.FunctionArgumentList;

    public Location? Location { get; }

    /// <summary>
    /// Gets the items of this list.
    /// </summary>
    public ImmutableArray<IFunctionArgumentNode> Items { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes() => Items;

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
