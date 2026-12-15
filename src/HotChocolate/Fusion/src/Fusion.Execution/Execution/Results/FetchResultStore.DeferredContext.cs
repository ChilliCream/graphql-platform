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
    private Dictionary<OperationRequirement, Dictionary<(Path Path, string Type), byte[]?>>?
        _deferredSnapshotContextValues;

    internal static bool IsDeferredContextMap(IValueSelectionNode map, ReadOnlySpan<RequirementContextRoot> roots)
    {
        var used = roots.Length <= 32 ? stackalloc bool[roots.Length] : new bool[roots.Length].AsSpan();
        used.Clear();
        return IsDeferredContextMap(map, roots, used, withinProjection: false) && !used.Contains(false);
    }

    private static bool IsDeferredContextMap(
        IValueSelectionNode map,
        ReadOnlySpan<RequirementContextRoot> roots,
        Span<bool> used,
        bool withinProjection)
    {
        switch (map)
        {
            case PathNode path:
                return IsContextPath(path, roots, used, withinProjection);
            case PathObjectValueSelectionNode pathObject:
                return IsContextPath(pathObject.Path, roots, used, withinProjection)
                    && IsDeferredContextMap(pathObject.ObjectValueSelection, roots, used, withinProjection: true);
            case PathListValueSelectionNode pathList:
                return IsContextPath(pathList.Path, roots, used, withinProjection)
                    && IsDeferredContextMap(pathList.ListValueSelection.ElementSelection, roots, used,
                        withinProjection: true);
            case ChoiceValueSelectionNode choice:
                foreach (var branch in choice.Branches)
                {
                    if (!IsDeferredContextMap(branch, roots, used, withinProjection))
                    {
                        return false;
                    }
                }

                return true;
            case ObjectValueSelectionNode { Fields.Length: > 0 } obj:
                foreach (var field in obj.Fields)
                {
                    if (field.ValueSelection is { } value
                        ? !IsDeferredContextMap(value, roots, used, withinProjection)
                        : !withinProjection)
                    {
                        return false;
                    }
                }

                return true;
            default:
                return false;
        }

        static bool IsContextPath(
            PathNode path, ReadOnlySpan<RequirementContextRoot> roots, Span<bool> used, bool withinProjection)
        {
            if (path.ContextName is not { } name)
            {
                return withinProjection;
            }

            for (var i = 0; i < roots.Length; i++)
            {
                if (string.Equals(name.Value, roots[i].Name, StringComparison.Ordinal))
                {
                    used[i] = true;
                    return true;
                }
            }

            return false;
        }
    }

    internal void CaptureDeferredContext(
        ReadOnlySpan<FetchResultStore> ancestors,
        OperationRequirement requirement,
        bool forSnapshot,
        FetchResultStore receiver)
    {
        ref var input = ref forSnapshot ? ref _deferredSnapshotContextValues : ref _deferredContextValues;
        if (ancestors.IsEmpty || input?.ContainsKey(requirement) is true
            || !TryGetDeferredContextPath(requirement, out var path)
            || receiver.SelectsDeferredContext(path, requirement.Map, default))
        {
            return;
        }

        Dictionary<(Path Path, string Type), byte[]?>? values = null;
        for (var i = 0; i < ancestors.Length; i++)
        {
            ancestors[i].ResolveDeferredContext(ancestors[..i], requirement, path, receiver, ref values);
        }

        if (values is not null)
        {
            input ??= [with(ReferenceEqualityComparer.Instance)];
            input.Add(requirement, values);
        }
    }

    private static bool TryGetDeferredContextPath(OperationRequirement requirement, out SelectionPath path)
    {
        var roots = requirement.ContextRoots.AsSpan();
        path = roots.IsEmpty ? SelectionPath.Root : roots[0].Path;
        if (roots.IsEmpty || path.Equals(requirement.Path) || !path.IsParentOfOrSame(requirement.Path))
        {
            return false;
        }

        foreach (var root in roots)
        {
            if (!root.TypeNames.IsEmpty || !path.Equals(root.Path))
            {
                return false;
            }
        }

        // Repeated names fail map validation because only the first matching binding is used.
        return IsDeferredContextMap(requirement.Map, roots);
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
        SelectionPath path,
        FetchResultStore receiver,
        ref Dictionary<(Path Path, string Type), byte[]?>? values)
    {
        using var buffer = new PooledArrayWriter();
        var writer = new JsonWriter(buffer, default);
        var contextRoots = requirement.ContextRoots.AsSpan();
        var roots = new ContextRootElement[contextRoots.Length];

        lock (_lock)
        {
            foreach (var element in CollectTargetElementsUnsafe(path))
            {
                if (element.ValueKind is not JsonValueKind.Object)
                {
                    continue;
                }

                var key = (element.Path, element.AssertSelectionSet().Type.Name);
                if (values?.ContainsKey(key) is true || receiver.ShadowsDeferredContext(path, requirement, element))
                {
                    continue;
                }

                // A nearer compiled owner can apply even if it did not return a context object at this path.
                var hasNearerOwner = false;
                foreach (var store in nearer)
                {
                    if (store.ShadowsDeferredContext(path, requirement, element))
                    {
                        hasNearerOwner = true;
                        break;
                    }
                }

                if (!hasNearerOwner && !SelectsDeferredContext(path, requirement.Map, element))
                {
                    continue;
                }

                byte[]? value = null;
                if (!hasNearerOwner && !element.IsNullOrInvalidated)
                {
                    for (var i = 0; i < roots.Length; i++)
                    {
                        roots[i] = new ContextRootElement(contextRoots[i].Name, element);
                    }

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
        // Captured entries only contain requirements with a verified common path.
        var path = requirement.ContextRoots[0].Path;
        var element = GetContextAncestor(anchor, CountFieldSegments(requirement.Path) - CountFieldSegments(path));
        if (element.ValueKind is JsonValueKind.Object
            && values.TryGetValue((element.Path, element.AssertSelectionSet().Type.Name), out value)
            && !ShadowsDeferredContext(path, requirement, element))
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

    private bool ShadowsDeferredContext(SelectionPath path, OperationRequirement requirement,
        CompositeResultElement context)
        => requirement.Map is PathNode
            ? SelectsDeferredContext(path, requirement.Map, context)
            : SelectsDeferredContext(_operation.RootSelectionSet, path, 0, CountFieldSegments(path),
                requirement.Map, context, overlap: true);

    internal bool SelectsDeferredContext(
        SelectionPath path,
        IValueSelectionNode map,
        CompositeResultElement context)
        => SelectsDeferredContext(_operation.RootSelectionSet, path, 0, CountFieldSegments(path), map, context,
            overlap: false);

    private bool SelectsDeferredContext(
        SelectionSet set,
        SelectionPath path,
        int index,
        int remainingFields,
        IValueSelectionNode map,
        CompositeResultElement context,
        bool overlap)
    {
        if (index == path.Length)
        {
            return overlap
                ? OverlapsDeferredContext(set, map)
                : SelectsDeferredContext(set, map, context, (set, context));
        }

        var segment = path[index];
        if (segment.Kind is SelectionPathSegmentKind.InlineFragment)
        {
            return MatchesType(set, segment.Name)
                && SelectsDeferredContext(set, path, index + 1, remainingFields, map, context, overlap);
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

            var selected = SelectsDeferredContext(_operation.GetSelectionSet(selection, type), path, index + 1,
                remainingFields - 1, map, context, overlap);
            if (selected == overlap)
            {
                return overlap;
            }

            matched = !overlap;
        }

        return matched;
    }

    // A selected projection source shadows the tuple even if its projected fields are missing.
    private bool OverlapsDeferredContext(SelectionSet root, IValueSelectionNode map)
        => map switch
        {
            PathNode path => OverlapsPath(root, path),
            PathObjectValueSelectionNode obj => OverlapsPath(root, obj.Path)
                || OverlapsDeferredContext(root, obj.ObjectValueSelection),
            PathListValueSelectionNode list => OverlapsPath(root, list.Path)
                || OverlapsDeferredContext(root, list.ListValueSelection.ElementSelection),
            ChoiceValueSelectionNode choice => choice.Branches.Any(branch => OverlapsDeferredContext(root, branch)),
            ObjectValueSelectionNode obj => obj.Fields.Any(field => field.ValueSelection is { } value
                && OverlapsDeferredContext(root, value)),
            _ => false
        };

    private bool OverlapsPath(SelectionSet root, PathNode path)
        => path.ContextName is not null && MatchesType(root, path.TypeName?.Value)
            && SelectsDeferredContext(root, path.PathSegment, default, (root, default), null, overlap: true);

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
        IValueSelectionNode? projection,
        bool overlap = false)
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
                if ((concreteType is not null && type.Name != concreteType) || !MatchesType(child,
                    segment.TypeName?.Value))
                {
                    continue;
                }

                var selected = segment.PathSegment is { } next
                    ? SelectsDeferredContext(child, next, childContext, root, projection, overlap)
                    : childProjection is not null && SelectsDeferredContext(child, childProjection, childContext, root);
                if (selected == overlap)
                {
                    return overlap;
                }

                matched = !overlap;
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
