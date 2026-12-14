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
    private Dictionary<OperationRequirement, Dictionary<(Path Path, string Type), byte[]?>>? _deferredContextValues;
    private Dictionary<OperationRequirement, Dictionary<(Path Path, string Type), byte[]?>>? _deferredSnapshotContextValues;

    internal static bool IsDeferredContextMap(IValueSelectionNode map, string contextName)
        => IsDeferredContextMap(map, contextName, withinProjection: false);

    private static bool IsDeferredContextMap(IValueSelectionNode map, string contextName, bool withinProjection)
    {
        switch (map)
        {
            case PathNode path:
                return IsContextPath(path);
            case PathObjectValueSelectionNode pathObject:
                return IsContextPath(pathObject.Path)
                    && IsDeferredContextMap(pathObject.ObjectValueSelection, contextName, withinProjection: true);
            case PathListValueSelectionNode pathList:
                return IsContextPath(pathList.Path)
                    && IsDeferredContextMap(pathList.ListValueSelection.ElementSelection, contextName, withinProjection: true);
            case ChoiceValueSelectionNode choice:
                foreach (var branch in choice.Branches)
                {
                    if (!IsDeferredContextMap(branch, contextName, withinProjection))
                    {
                        return false;
                    }
                }

                return true;
            case ObjectValueSelectionNode { Fields.Length: > 0 } obj:
                foreach (var field in obj.Fields)
                {
                    if (field.ValueSelection is { } value
                        ? !IsDeferredContextMap(value, contextName, withinProjection)
                        : !withinProjection)
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }

        bool IsContextPath(PathNode path)
            => path.ContextName is { } name ? name.Value == contextName : withinProjection;
    }

    internal void CaptureDeferredContext(
        ReadOnlySpan<FetchResultStore> ancestors,
        OperationRequirement requirement,
        RequirementContextRoot contextRoot,
        bool forSnapshot,
        FetchResultStore receiver)
    {
        ref var input = ref forSnapshot ? ref _deferredSnapshotContextValues : ref _deferredContextValues;
        if (ancestors.IsEmpty || input?.ContainsKey(requirement) is true
            || receiver.SelectsDeferredContext(contextRoot, requirement.Map, default))
        {
            return;
        }

        Dictionary<(Path Path, string Type), byte[]?>? values = null;
        for (var i = 0; i < ancestors.Length; i++)
        {
            ancestors[i].ResolveDeferredContext(ancestors[..i], requirement, contextRoot, receiver, ref values);
        }

        if (values is not null)
        {
            input ??= [with(ReferenceEqualityComparer.Instance)];
            input.Add(requirement, values);
        }
    }

    internal void ReleaseDeferredContext()
    {
        lock (_lock)
        {
            _deferredContextValues = null;
        }
    }

    private void ResolveDeferredContext(
        ReadOnlySpan<FetchResultStore> nearer,
        OperationRequirement requirement,
        RequirementContextRoot contextRoot,
        FetchResultStore receiver,
        ref Dictionary<(Path Path, string Type), byte[]?>? values)
    {
        using var buffer = new PooledArrayWriter();
        var writer = new JsonWriter(buffer, default);
        var roots = new ContextRootElement[1];

        lock (_lock)
        {
            foreach (var element in CollectTargetElementsUnsafe(contextRoot.Path))
            {
                if (element.ValueKind is not JsonValueKind.Object)
                {
                    continue;
                }

                var key = (element.Path, element.AssertSelectionSet().Type.Name);
                if (values?.ContainsKey(key) is true || receiver.SelectsDeferredContext(contextRoot, requirement.Map, element))
                {
                    continue;
                }

                // A nearer compiled owner can apply even if it did not return a context object at this path.
                var hasNearerOwner = false;
                foreach (var store in nearer)
                {
                    if (store.SelectsDeferredContext(contextRoot, requirement.Map, element))
                    {
                        hasNearerOwner = true;
                        break;
                    }
                }

                if (!hasNearerOwner && !SelectsDeferredContext(contextRoot, requirement.Map, element))
                {
                    continue;
                }

                byte[]? value = null;
                if (!hasNearerOwner && !element.IsNullOrInvalidated)
                {
                    roots[0] = new ContextRootElement(contextRoot.Name, element);
                    buffer.Reset();
                    writer.Reset(buffer);
                    if (ResultDataMapper.TryMap(
                        element, requirement.Map, requirement.Type, _schema, roots, requirement.InternalAlias, writer))
                    {
                        value = buffer.WrittenSpan.ToArray();
                    }
                }

                values ??= [];
                values.Add(key, value);
            }
        }
    }

    private bool TryGetDeferredContext(
        OperationRequirement requirement,
        CompositeResultElement anchor,
        Dictionary<(Path Path, string Type), byte[]?> values,
        out byte[]? value)
    {
        var root = requirement.ContextRoots[0];
        var element = GetContextAncestor(anchor, CountFieldSegments(requirement.Path) - CountFieldSegments(root.Path));
        if (element.ValueKind is JsonValueKind.Object
            && values.TryGetValue((element.Path, element.AssertSelectionSet().Type.Name), out value)
            && !SelectsDeferredContext(root, requirement.Map, element))
        {
            return true;
        }

        value = null;
        return false;
    }

    private static CompositeResultElement GetContextAncestor(CompositeResultElement element, int levels)
    {
        for (var i = 0; i < levels && element.ValueKind is JsonValueKind.Object; i++)
        {
            do
            {
                element = element.Parent;
            }
            while (element.ValueKind is JsonValueKind.Array);
        }

        return element;
    }

    internal bool SelectsDeferredContext(
        RequirementContextRoot root,
        IValueSelectionNode map,
        CompositeResultElement context)
        => SelectsDeferredContext(_operation.RootSelectionSet, root.Path, 0, CountFieldSegments(root.Path), map, context);

    private bool SelectsDeferredContext(
        SelectionSet set,
        SelectionPath path,
        int index,
        int remainingFields,
        IValueSelectionNode map,
        CompositeResultElement context)
    {
        if (index == path.Length)
        {
            return SelectsDeferredContext(set, map, context, (set, context));
        }

        var segment = path[index];
        if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
        {
            return MatchesType(set, segment.Name)
                && SelectsDeferredContext(set, path, index + 1, remainingFields, map, context);
        }

        if (!set.TryGetSelection(segment.Name, out var selection) || selection.IsLeaf || !IsActive(selection))
        {
            return false;
        }

        var concreteType = GetConcreteType(GetContextAncestor(context, remainingFields - 1));
        var matched = false;
        foreach (var type in _operation.GetPossibleTypes(selection))
        {
            if (concreteType is not null && type.Name != concreteType)
            {
                continue;
            }

            if (!SelectsDeferredContext(_operation.GetSelectionSet(selection, type), path, index + 1, remainingFields - 1, map, context))
            {
                return false;
            }

            matched = true;
        }

        return matched;
    }

    private bool SelectsDeferredContext(
        SelectionSet set,
        IValueSelectionNode map,
        CompositeResultElement context,
        (SelectionSet Set, CompositeResultElement Element) root)
    {
        switch (map)
        {
            case PathNode path:
                return SelectsPath(path, null);
            case PathObjectValueSelectionNode pathObject:
                return SelectsPath(pathObject.Path, pathObject.ObjectValueSelection);
            case PathListValueSelectionNode pathList:
                return SelectsPath(pathList.Path, pathList.ListValueSelection);
            case ChoiceValueSelectionNode choice:
                foreach (var branch in choice.Branches)
                {
                    if (!SelectsDeferredContext(set, branch, context, root))
                    {
                        return false;
                    }
                }

                return true;
            case ObjectValueSelectionNode obj:
                foreach (var field in obj.Fields)
                {
                    if (field.ValueSelection is { } value
                        ? !SelectsDeferredContext(set, value, context, root)
                        : !SelectsDeferredContext(set, new PathSegmentNode(field.Name), context, root, null))
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }

        bool SelectsPath(PathNode path, IValueSelectionNode? projection)
        {
            var start = path.ContextName is null ? (Set: set, Element: context) : root;
            return MatchesType(start.Set, path.TypeName?.Value)
                && SelectsDeferredContext(start.Set, path.PathSegment, start.Element, root, projection);
        }
    }

    private bool SelectsDeferredContext(
        SelectionSet set,
        PathSegmentNode segment,
        CompositeResultElement context,
        (SelectionSet Set, CompositeResultElement Element) root,
        IValueSelectionNode? projection)
    {
        if (!set.TryGetSelection(segment.FieldName.Value, out var selection)
            || selection.Field.Name != segment.FieldName.Value
            || !IsActive(selection))
        {
            return false;
        }

        var arguments = FieldSelectionMapValueNodeConverter.Convert(segment.Arguments);
        foreach (var syntax in selection.SyntaxNodes)
        {
            if (!Includes(syntax.PathConditionFlags)
                || !syntax.Node.Arguments.SequenceEqual(arguments, SyntaxComparer.BySyntax))
            {
                continue;
            }

            var next = segment.PathSegment;
            if (next is null && projection is null)
            {
                return true;
            }

            if (selection.IsLeaf)
            {
                return false;
            }

            CompositeResultElement childContext = default;
            if (context.ValueKind is JsonValueKind.Object)
            {
                context.TryGetProperty(segment.FieldName.Value, out childContext);
            }

            if (next is null && projection is ListValueSelectionNode list)
            {
                var hasConcreteItem = false;
                if (childContext.ValueKind is JsonValueKind.Array)
                {
                    foreach (var item in childContext.EnumerateArray())
                    {
                        if (GetConcreteType(item) is null)
                        {
                            continue;
                        }

                        if (!SelectsChildren(item, list.ElementSelection))
                        {
                            return false;
                        }

                        hasConcreteItem = true;
                    }
                }

                return hasConcreteItem || SelectsChildren(default, list.ElementSelection);
            }

            return SelectsChildren(childContext, projection);
        }

        return false;

        bool SelectsChildren(CompositeResultElement childContext, IValueSelectionNode? childProjection)
        {
            var concreteType = GetConcreteType(childContext);
            var matched = false;
            foreach (var type in _operation.GetPossibleTypes(selection))
            {
                var child = _operation.GetSelectionSet(selection, type);
                if ((concreteType is not null && type.Name != concreteType) || !MatchesType(child, segment.TypeName?.Value))
                {
                    continue;
                }

                var selected = segment.PathSegment is { } next
                    ? SelectsDeferredContext(child, next, childContext, root, projection)
                    : childProjection is not null && SelectsDeferredContext(child, childProjection, childContext, root);
                if (!selected)
                {
                    return false;
                }

                matched = true;
            }

            return matched;
        }
    }

    private bool IsActive(Selection selection)
        => selection.IsIncludedWide(_includeFlags, _wideIncludeFlags)
            && !selection.IsDeferredWide(_deferFlags, _wideDeferFlags);

    private bool Includes(ConditionFlags required)
    {
        if ((_includeFlags & required.Word0) != required.Word0)
        {
            return false;
        }

        var overflow = required.Overflow.AsSpan();
        var active = _wideIncludeFlags.AsSpan();
        for (var i = 0; i < overflow.Length; i++)
        {
            var word = i < active.Length ? active[i] : 0;
            if ((word & overflow[i]) != overflow[i])
            {
                return false;
            }
        }

        return true;
    }

    private static string? GetConcreteType(CompositeResultElement context)
        => context.ValueKind is JsonValueKind.Object && context.AssertSelectionSet().Type is IObjectTypeDefinition type
            ? type.Name
            : null;

    private bool MatchesType(SelectionSet set, string? typeName)
        => typeName is null || _schema.Types.GetType<IOutputTypeDefinition>(typeName).IsAssignableFrom(set.Type);
}
