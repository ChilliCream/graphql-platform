using System.Collections.Immutable;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// Represents a function call on a value, written <c>receiver-&gt;name(arguments)</c>.
/// </summary>
public sealed class FunctionCallNode : IValueSelectionNode
{
    public FunctionCallNode(
        IValueSelectionNode receiver,
        NameNode name,
        ImmutableArray<IFunctionArgumentNode> arguments)
        : this(null, receiver, name, arguments)
    {
    }

    public FunctionCallNode(
        Location? location,
        IValueSelectionNode receiver,
        NameNode name,
        ImmutableArray<IFunctionArgumentNode> arguments)
    {
        ArgumentNullException.ThrowIfNull(receiver);
        ArgumentNullException.ThrowIfNull(name);

        Location = location;
        Receiver = receiver;
        Name = name;
        Arguments = arguments.IsDefault ? [] : arguments;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.FunctionCall;

    public Location? Location { get; }

    /// <summary>
    /// Gets the value the function is called on.
    /// </summary>
    public IValueSelectionNode Receiver { get; }

    /// <summary>
    /// Gets the name of the function.
    /// </summary>
    public NameNode Name { get; }

    /// <summary>
    /// Gets the arguments of the call.
    /// </summary>
    public ImmutableArray<IFunctionArgumentNode> Arguments { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Receiver;
        yield return Name;

        foreach (var argument in Arguments)
        {
            yield return argument;
        }
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
