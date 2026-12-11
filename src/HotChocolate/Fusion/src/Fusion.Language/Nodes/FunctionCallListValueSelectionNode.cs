namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a list value selection applied to the result of a function call, such as
/// <c>items-&gt;sort()[id]</c>.
/// </summary>
public sealed class FunctionCallListValueSelectionNode : IValueSelectionNode
{
    public FunctionCallListValueSelectionNode(
        IValueSelectionNode receiver,
        ListValueSelectionNode listValueSelection)
        : this(null, receiver, listValueSelection)
    {
    }

    public FunctionCallListValueSelectionNode(
        Location? location,
        IValueSelectionNode receiver,
        ListValueSelectionNode listValueSelection)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(listValueSelection);

        Location = location;
        Receiver = receiver;
        ListValueSelection = listValueSelection;
    }

    public FieldSelectionMapSyntaxKind Kind
        => FieldSelectionMapSyntaxKind.FunctionCallListValueSelection;

    public Location? Location { get; }

    /// <summary>
    /// Gets the function call, or the function call continued by a path, this selection applies to.
    /// </summary>
    public IValueSelectionNode Receiver { get; }

    /// <summary>
    /// Gets the list value selection applied to the result of the receiver.
    /// </summary>
    public ListValueSelectionNode ListValueSelection { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Receiver;
        yield return ListValueSelection;
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
