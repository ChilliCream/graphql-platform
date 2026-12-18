using System.Collections.Immutable;

namespace HotChocolate.Fusion.Language;

/// <summary>
/// <see cref="ObjectFieldSelectionNode"/> represents a field within a
/// <see cref="ObjectValueSelectionNode"/>.
/// </summary>
public sealed class ObjectFieldSelectionNode : IFieldSelectionMapSyntaxNode
{
    public ObjectFieldSelectionNode(NameNode name)
        : this(null, name, [], null)
    {
    }

    public ObjectFieldSelectionNode(NameNode name, IValueSelectionNode? valueSelection)
        : this(null, name, [], valueSelection)
    {
    }

    public ObjectFieldSelectionNode(Location? location, NameNode name, IValueSelectionNode? valueSelection)
        : this(location, name, [], valueSelection)
    {
    }

    public ObjectFieldSelectionNode(
        Location? location,
        NameNode name,
        ImmutableArray<ArgumentNode> arguments,
        IValueSelectionNode? valueSelection)
        : this(location, name, arguments, valueSelection, false)
    {
    }

    public ObjectFieldSelectionNode(
        Location? location,
        NameNode name,
        ImmutableArray<ArgumentNode> arguments,
        IValueSelectionNode? valueSelection,
        bool isNameQuoted)
    {
        ArgumentNullException.ThrowIfNull(name);

        Location = location;
        Name = name;
        IsNameQuoted = isNameQuoted;
        Arguments = arguments.IsDefault ? [] : arguments;
        ValueSelection = valueSelection;
    }

    public FieldSelectionMapSyntaxKind Kind => FieldSelectionMapSyntaxKind.ObjectFieldSelection;

    public Location? Location { get; }

    /// <summary>
    /// Gets the member name, or the unquoted key when <see cref="IsNameQuoted"/> is <c>true</c>.
    /// </summary>
    public NameNode Name { get; }

    /// <summary>
    /// Gets a value indicating whether the member name is written as a quoted key.
    /// </summary>
    public bool IsNameQuoted { get; }

    /// <summary>
    /// Gets a value indicating whether <see cref="IsNameQuoted"/> is serialized, which is only
    /// the case for a quoted member name.
    /// </summary>
    public bool ShouldSerializeIsNameQuoted() => IsNameQuoted;

    /// <summary>
    /// Gets the arguments applied to this field.
    /// </summary>
    public ImmutableArray<ArgumentNode> Arguments { get; }

    public IValueSelectionNode? ValueSelection { get; }

    public IEnumerable<IFieldSelectionMapSyntaxNode> GetNodes()
    {
        yield return Name;

        foreach (var argument in Arguments)
        {
            yield return argument;
        }

        if (ValueSelection is not null)
        {
            yield return ValueSelection;
        }
    }

    public override string ToString() => this.Print();

    public string ToString(bool indented) => this.Print(indented);

    public string ToString(StringSyntaxWriterOptions options) => this.Print(true, options);
}
