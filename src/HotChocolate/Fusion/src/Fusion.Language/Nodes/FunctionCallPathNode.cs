namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a path continued on the result of a function call, such as
/// <c>addresses-&gt;first().city</c>.
/// </summary>
public sealed class FunctionCallPathNode : IValueSelectionNode
{
    public FunctionCallPathNode(IValueSelectionNode receiver, PathSegmentNode pathSegment)
        : this(null, receiver, pathSegment)
    {
    }

    public FunctionCallPathNode(
        Location? location,
        IValueSelectionNode receiver,
        PathSegmentNode pathSegment)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(pathSegment);

        Location = location;
        Receiver = receiver;
        PathSegment = pathSegment;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.FunctionCallPath;

    public Location? Location { get; }

    /// <summary>
    /// Gets the function call, or the function call continued by a path, this path applies to.
    /// </summary>
    public IValueSelectionNode Receiver { get; }

    /// <summary>
    /// Gets the path segment selected on the result of the receiver.
    /// </summary>
    public PathSegmentNode PathSegment { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Receiver;
        yield return PathSegment;
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
