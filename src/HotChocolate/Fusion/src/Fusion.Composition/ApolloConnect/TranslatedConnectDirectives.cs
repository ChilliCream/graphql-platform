using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.ApolloConnect;

/// <summary>
/// Records which native connector directive applications came from Apollo translation
/// and their origin labels. For a connector on a type, it also records the type and the
/// position among the connectors of that type.
/// </summary>
internal sealed class TranslatedConnectDirectives
{
    private readonly Dictionary<Directive, string?> _labels =
        [with(ReferenceEqualityComparer.Instance)];

    private readonly Dictionary<Directive, (string TypeName, int Index)> _typeConnectors =
        [with(ReferenceEqualityComparer.Instance)];

    private readonly Dictionary<MutableInputFieldDefinition, Directive> _argumentOwners =
        [with(ReferenceEqualityComparer.Instance)];

    public void AddArgument(Directive directive, MutableInputFieldDefinition argument)
        => _argumentOwners.Add(argument, directive);

    public bool IsArgumentOwnedByAnotherDirective(
        Directive directive,
        MutableInputFieldDefinition argument)
        => _argumentOwners.TryGetValue(argument, out var owner)
            && !ReferenceEquals(owner, directive);

    public void Add(Directive directive, string? label)
        => _labels.Add(directive, label);

    public void AddTypeConnector(Directive directive, string typeName, int index)
        => _typeConnectors.Add(directive, (typeName, index));

    public (string TypeName, int Index)? GetTypeConnector(Directive directive)
        => _typeConnectors.TryGetValue(directive, out var typeConnector) ? typeConnector : null;

    public string? GetLabel(Directive directive)
        => _labels.GetValueOrDefault(directive);

    public bool Contains(Directive directive)
        => _labels.ContainsKey(directive);
}
