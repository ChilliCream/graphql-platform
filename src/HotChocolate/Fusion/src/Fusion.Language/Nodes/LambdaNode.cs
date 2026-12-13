namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a lambda argument of a function call, written <c>parameter =&gt; body</c>, such as
/// <c>i =&gt; i.status-&gt;eq("ACTIVE")</c>.
/// </summary>
public sealed class LambdaNode : IFunctionArgumentNode
{
    public LambdaNode(NameNode parameter, IValueSelectionNode body)
        : this(null, parameter, body)
    {
    }

    public LambdaNode(Location? location, NameNode parameter, IValueSelectionNode body)
    {
        ArgumentNullException.ThrowIfNull(parameter);
        ArgumentNullException.ThrowIfNull(body);

        Location = location;
        Parameter = parameter;
        Body = body;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.Lambda;

    public Location? Location { get; }

    /// <summary>
    /// Gets the name of the lambda parameter.
    /// </summary>
    public NameNode Parameter { get; }

    /// <summary>
    /// Gets the value selection evaluated for each invocation of the lambda.
    /// </summary>
    public IValueSelectionNode Body { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Parameter;
        yield return Body;
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
