namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a fixed value written <c>$(literal)</c>, such as <c>$("order")</c>.
/// </summary>
public sealed class LiteralValueSelectionNode : IValueSelectionNode
{
    public LiteralValueSelectionNode(IValueNode value)
        : this(null, value)
    {
    }

    public LiteralValueSelectionNode(Location? location, IValueNode value)
    {
        ArgumentNullException.ThrowIfNull(value);

        Location = location;
        Value = value;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.LiteralValueSelection;

    public Location? Location { get; }

    /// <summary>
    /// Gets the fixed value.
    /// </summary>
    public IValueNode Value { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Value;
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
