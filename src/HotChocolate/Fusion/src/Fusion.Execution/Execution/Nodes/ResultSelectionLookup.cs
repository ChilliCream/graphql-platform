using HotChocolate.Fusion.Text.Json;

namespace HotChocolate.Fusion.Execution.Nodes;

/// <summary>
/// The child selections and source aliases applicable to one or more runtime types.
/// </summary>
internal sealed class ResultSelectionLookup
{
    private const int SmallThreshold = 8;
    private readonly ResultSelection[] _fields;
    private readonly SourceResponseNameMapping[]? _mappings;
    private readonly Dictionary<string, ResultSelectionSet?>? _children;

    public static readonly ResultSelectionLookup Empty = new([], null);

    public ResultSelectionLookup(ResultSelection[] fields, SourceResponseNameMapping[]? mappings)
    {
        _fields = fields;
        _mappings = mappings;

        if (fields.Length >= SmallThreshold)
        {
            _children = new Dictionary<string, ResultSelectionSet?>(fields.Length, StringComparer.Ordinal);
            foreach (var field in fields)
            {
                _children[field.ResponseName] = field.Child;
            }
        }
    }

    internal ReadOnlySpan<ResultSelection> Fields => _fields;

    internal ReadOnlySpan<SourceResponseNameMapping> Mappings => _mappings;

    internal bool UsesDictionaryLookup => _children is not null;

    public bool HasSourceResponseNameMappings => _mappings is not null;

    public ResultSelectionSet? TryGetChild(Selection selection)
        => selection.IsLeaf ? null : TryGetChild(selection.ResponseName);

    public ResultSelectionSet? TryGetChild(string responseName)
    {
        if (_children is not null)
        {
            _children.TryGetValue(responseName, out var child);
            return child;
        }

        foreach (var field in _fields)
        {
            if (field.ResponseName == responseName)
            {
                return field.Child;
            }
        }

        return null;
    }

    public bool TryMapSourceResponseName(
        SourceResultProperty property,
        out SourceResponseNameMapping mapping)
    {
        foreach (ref readonly var candidate in Mappings)
        {
            if (property.NameEquals(candidate.SourceResponseNameUtf8))
            {
                mapping = candidate;
                return true;
            }
        }

        mapping = default;
        return false;
    }

    public bool TryMapResponseName(string responseName, out SourceResponseNameMapping mapping)
    {
        foreach (ref readonly var candidate in Mappings)
        {
            if (candidate.ResponseName == responseName)
            {
                mapping = candidate;
                return true;
            }
        }

        mapping = default;
        return false;
    }
}
