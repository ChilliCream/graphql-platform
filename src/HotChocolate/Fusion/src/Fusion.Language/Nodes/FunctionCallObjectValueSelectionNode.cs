namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents an object value selection applied to the result of a function call, such as
/// <c>items-&gt;first().{ id }</c>.
/// </summary>
public sealed class FunctionCallObjectValueSelectionNode : IValueSelectionNode
{
    public FunctionCallObjectValueSelectionNode(
        IValueSelectionNode receiver,
        ObjectValueSelectionNode objectValueSelection)
        : this(null, receiver, objectValueSelection)
    {
    }

    public FunctionCallObjectValueSelectionNode(
        Location? location,
        IValueSelectionNode receiver,
        ObjectValueSelectionNode objectValueSelection)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(objectValueSelection);

        Location = location;
        Receiver = receiver;
        ObjectValueSelection = objectValueSelection;
    }

    public FieldSelectionMapSyntaxKind Kind
        => FieldSelectionMapSyntaxKind.FunctionCallObjectValueSelection;

    public Location? Location { get; }

    /// <summary>
    /// Gets the function call, or the function call continued by a path, this selection applies to.
    /// </summary>
    public IValueSelectionNode Receiver { get; }

    /// <summary>
    /// Gets the object value selection applied to the result of the receiver.
    /// </summary>
    public ObjectValueSelectionNode ObjectValueSelection { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Receiver;
        yield return ObjectValueSelection;
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
