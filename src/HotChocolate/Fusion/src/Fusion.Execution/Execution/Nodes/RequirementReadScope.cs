using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Language;
using HotChocolate.Language;
using HotChocolate.Types;
using ArgumentNode = HotChocolate.Language.ArgumentNode;
using FusionNameNode = HotChocolate.Fusion.Language.NameNode;

namespace HotChocolate.Fusion.Execution.Nodes;

/// <summary>
/// The response keys of the bound reads of a requirement, by path segment of its map and
/// runtime type of the element the segment is read from.
/// </summary>
internal sealed class RequirementReadScope
{
    private readonly Entry[] _entries;

    private RequirementReadScope(Entry[] entries)
    {
        _entries = entries;
    }

    /// <summary>
    /// Gets the scope of reads that could not be bound; it resolves no segment.
    /// </summary>
    public static RequirementReadScope Empty { get; } = new([]);

    /// <summary>
    /// Gets the response key that <paramref name="segment"/> reads from an element of
    /// <paramref name="runtimeType"/> and the scope of the reads below it, which is null
    /// when the read has no bound children.
    /// </summary>
    public bool TryGetResponseKey(
        IFieldSelectionMapSyntaxNode segment,
        IComplexTypeDefinition runtimeType,
        [NotNullWhen(true)] out string? responseKey,
        out RequirementReadScope? children)
    {
        var entries = _entries;

        for (var i = 0; i < entries.Length; i++)
        {
            ref readonly var entry = ref entries[i];

            if (ReferenceEquals(entry.Segment, segment)
                && ReferenceEquals(entry.RuntimeType, runtimeType))
            {
                responseKey = entry.ResponseKey;
                children = entry.Children;
                return true;
            }
        }

        responseKey = null;
        children = null;
        return false;
    }

    /// <summary>
    /// Resolves the segments of <paramref name="map"/> against the bound
    /// <paramref name="reads"/> for every runtime type of <paramref name="parents"/>.
    /// </summary>
    public static RequirementReadScope Create(
        IValueSelectionNode map,
        SelectionSetNode reads,
        List<SelectionSet> parents,
        ISchemaDefinition schema)
    {
        if (reads.Selections.Count == 0)
        {
            return Empty;
        }

        var segments = new List<SegmentRead>();
        CollectSegments(map, segments, schema);
        return new Builder(segments, schema).Build(reads, parents);
    }

    private static void CollectSegments(
        IFieldSelectionMapSyntaxNode node,
        List<SegmentRead> segments,
        ISchemaDefinition schema)
    {
        if (node is PathNode path)
        {
            var isContext = path.ContextName is not null;
            var condition = GetType(path.TypeName, schema);

            for (var segment = path.PathSegment; segment is not null; segment = segment.PathSegment)
            {
                segments.Add(new SegmentRead(
                    segment,
                    segment.FieldName.Value,
                    FieldSelectionMapValueNodeConverter.Convert(segment.Arguments),
                    isContext,
                    condition));
                condition = GetType(segment.TypeName, schema);
            }

            return;
        }

        if (node is ObjectFieldSelectionNode { ValueSelection: null } field)
        {
            segments.Add(new SegmentRead(
                field,
                field.Name.Value,
                FieldSelectionMapValueNodeConverter.Convert(field.Arguments),
                IsContext: false,
                Condition: null));
            return;
        }

        foreach (var child in node.GetNodes())
        {
            CollectSegments(child, segments, schema);
        }
    }

    private static IOutputTypeDefinition? GetType(
        FusionNameNode? typeName,
        ISchemaDefinition schema)
        => typeName is null
            ? null
            : schema.Types.GetType<IOutputTypeDefinition>(typeName.Value);

    private static bool TryResolveRead(
        SelectionSetNode reads,
        in SegmentRead segment,
        ISchemaDefinition schema,
        IComplexTypeDefinition runtimeType,
        out FieldNode? match)
    {
        match = null;

        foreach (var selection in reads.Selections)
        {
            FieldNode? candidate = null;

            if (selection is FieldNode field)
            {
                if ((field.Name.Value == segment.Name
                        && OperationRequirement.HaveSameArguments(
                            segment.Arguments,
                            field.Arguments))
                    || (segment.IsContext
                        && segment.Arguments.Count == 0
                        && field.Alias?.Value == segment.Name))
                {
                    candidate = field;
                }
            }
            else if (selection is InlineFragmentNode fragment
                && (fragment.TypeCondition is null
                    || schema.Types
                        .GetType<IOutputTypeDefinition>(fragment.TypeCondition.Name.Value)
                        .IsAssignableFrom(runtimeType)))
            {
                if (!TryResolveRead(
                    fragment.SelectionSet, segment, schema, runtimeType, out candidate))
                {
                    return false;
                }
            }

            if (candidate is not null)
            {
                if (match is not null && !SyntaxComparer.BySyntax.Equals(match, candidate))
                {
                    return false;
                }

                match = candidate;
            }
        }

        return true;
    }

    private sealed class Builder(List<SegmentRead> segments, ISchemaDefinition schema)
    {
        private readonly Dictionary<FieldNode, RequirementReadScope> _children =
            [with(ReferenceEqualityComparer.Instance)];

        public RequirementReadScope Build(SelectionSetNode reads, List<SelectionSet> parents)
        {
            var runtimeTypes = new List<IComplexTypeDefinition>(parents.Count);

            foreach (var parent in parents)
            {
                if (!runtimeTypes.Contains(parent.Type, ReferenceEqualityComparer.Instance))
                {
                    runtimeTypes.Add(parent.Type);
                }
            }

            var entries = new List<Entry>();

            foreach (var runtimeType in runtimeTypes)
            {
                foreach (var segment in segments)
                {
                    // The type condition that precedes a segment is applied here, so an
                    // element of another runtime type finds no response key.
                    if (segment.Condition?.IsAssignableFrom(runtimeType) == false
                        || !TryResolveRead(reads, segment, schema, runtimeType, out var field)
                        || field is null)
                    {
                        continue;
                    }

                    var responseKey = field.Alias?.Value ?? field.Name.Value;
                    var children = field.SelectionSet is { } childReads
                        ? GetChildren(field, childReads, responseKey, parents)
                        : null;
                    entries.Add(new Entry(segment.Node, runtimeType, responseKey, children));
                }
            }

            return new RequirementReadScope([.. entries]);
        }

        private RequirementReadScope GetChildren(
            FieldNode field,
            SelectionSetNode childReads,
            string responseKey,
            List<SelectionSet> parents)
        {
            if (!_children.TryGetValue(field, out var children))
            {
                var selections = new List<Selection>(parents.Count);

                foreach (var parent in parents)
                {
                    if (parent.TryGetSelection(responseKey, out var selection))
                    {
                        selections.Add(selection);
                    }
                }

                children = Build(childReads, OperationRequirement.GetReadChildren(selections));
                _children.Add(field, children);
            }

            return children;
        }
    }

    private readonly record struct SegmentRead(
        IFieldSelectionMapSyntaxNode Node,
        string Name,
        IReadOnlyList<ArgumentNode> Arguments,
        bool IsContext,
        IOutputTypeDefinition? Condition);

    private readonly record struct Entry(
        IFieldSelectionMapSyntaxNode Segment,
        IComplexTypeDefinition RuntimeType,
        string ResponseKey,
        RequirementReadScope? Children);
}
