using System.Text.Json;
using HotChocolate.Buffers;
using HotChocolate.Execution;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Language;
using HotChocolate.Types;
using JsonWriter = HotChocolate.Text.Json.JsonWriter;

namespace HotChocolate.Fusion.Execution.Results;

internal sealed partial class FetchResultStore
{
    private Dictionary<OperationRequirement, Dictionary<Path, byte[]>>? _deferredContextValues;
    private Dictionary<OperationRequirement, Dictionary<Path, byte[]>>? _deferredSnapshotContextValues;

    internal bool SelectsDeferredContext(RequirementContextRoot root, PathNode read)
        => SelectsDeferredContext(_operation.RootSelectionSet, root.Path, 0, read);

    internal void CaptureDeferredContext(
        FetchResultStore producer,
        OperationRequirement requirement,
        RequirementContextRoot contextRoot,
        bool forSnapshot)
    {
        ref var input = ref forSnapshot ? ref _deferredSnapshotContextValues : ref _deferredContextValues;
        input ??= [with(ReferenceEqualityComparer.Instance)];
        if (!input.ContainsKey(requirement))
        {
            input.Add(requirement, producer.ResolveDeferredContext(requirement, contextRoot));
        }
    }

    internal void ReleaseDeferredContext()
    {
        lock (_lock)
        {
            _deferredContextValues = null;
        }
    }

    private Dictionary<Path, byte[]> ResolveDeferredContext(
        OperationRequirement requirement,
        RequirementContextRoot contextRoot)
    {
        var values = new Dictionary<Path, byte[]>();
        using var buffer = new PooledArrayWriter();
        var writer = new JsonWriter(buffer, default);
        var roots = new ContextRootElement[1];

        lock (_lock)
        {
            foreach (var element in CollectTargetElementsUnsafe(contextRoot.Path))
            {
                if (element.ValueKind is not JsonValueKind.Object || element.IsNullOrInvalidated)
                {
                    continue;
                }

                roots[0] = new ContextRootElement(contextRoot.Name, element);
                buffer.Reset();
                writer.Reset(buffer);
                if (ResultDataMapper.TryMap(
                    element, requirement.Map, requirement.Type, _schema, roots, requirement.InternalAlias, writer))
                {
                    values.Add(element.Path, buffer.WrittenSpan.ToArray());
                }
            }
        }

        return values;
    }

    private bool TryWriteDeferredContext(
        OperationRequirement requirement,
        CompositeResultElement anchor,
        Dictionary<Path, byte[]> values)
    {
        var contextDepth = CountFieldSegments(requirement.ContextRoots[0].Path);
        for (var i = CountFieldSegments(requirement.Path); i > contextDepth; i--)
        {
            do
            {
                anchor = anchor.Parent;
            }
            while (anchor.ValueKind is JsonValueKind.Array);
        }

        if (anchor.ValueKind is not JsonValueKind.Object || !values.TryGetValue(anchor.Path, out var value))
        {
            return false;
        }

        _jsonWriter.WriteRawValue(value);
        return true;
    }

    private bool SelectsDeferredContext(SelectionSet set, SelectionPath path, int index, PathNode read)
    {
        if (index == path.Length)
        {
            return MatchesType(set, read.TypeName?.Value) && SelectsDeferredContext(set, read.PathSegment);
        }

        var segment = path[index];
        if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
        {
            return MatchesType(set, segment.Name) && SelectsDeferredContext(set, path, index + 1, read);
        }

        if (!set.TryGetSelection(segment.Name, out var selection) || selection.IsLeaf)
        {
            return false;
        }

        foreach (var type in _operation.GetPossibleTypes(selection))
        {
            if (SelectsDeferredContext(_operation.GetSelectionSet(selection, type), path, index + 1, read))
            {
                return true;
            }
        }

        return false;
    }

    private bool SelectsDeferredContext(SelectionSet set, PathSegmentNode segment)
    {
        if (!set.TryGetSelection(segment.FieldName.Value, out var selection)
            || selection.Field.Name != segment.FieldName.Value)
        {
            return false;
        }

        var arguments = FieldSelectionMapValueNodeConverter.Convert(segment.Arguments);
        foreach (var syntax in selection.SyntaxNodes)
        {
            if (!syntax.Node.Arguments.SequenceEqual(arguments, SyntaxComparer.BySyntax))
            {
                continue;
            }

            if (segment.PathSegment is not { } next)
            {
                return true;
            }

            if (!selection.IsLeaf)
            {
                foreach (var type in _operation.GetPossibleTypes(selection))
                {
                    var child = _operation.GetSelectionSet(selection, type);
                    if (MatchesType(child, segment.TypeName?.Value) && SelectsDeferredContext(child, next))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool MatchesType(SelectionSet set, string? typeName)
        => typeName is null || _schema.Types.GetType<IOutputTypeDefinition>(typeName).IsAssignableFrom(set.Type);
}
