using System.Collections.Immutable;
using HotChocolate.Fusion.Converters;
using HotChocolate.Fusion.Language;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Rewriters;

public sealed class ValueSelectionToSelectionSetRewriter(
    ISchemaDefinition schema,
    bool ignoreMissingTypeSystemMembers = false)
{
    private readonly MergeSelectionSetRewriter _mergeSelectionSetRewriter
        = new(schema, ignoreMissingTypeSystemMembers);

    /// <summary>
    /// Turns the value selection into a selection set on the given type. Context paths add no
    /// selections, and a path whose object or list selection reads only contexts selects
    /// <c>__typename</c>.
    /// </summary>
    /// <param name="node">
    /// The value selection to convert.
    /// </param>
    /// <param name="type">
    /// The type the selection set is declared on.
    /// </param>
    /// <returns>
    /// The selection set, or a selection set without selections if the value selection only
    /// consists of context paths.
    /// </returns>
    public SelectionSetNode Rewrite(IValueSelectionNode node, ITypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(node);
        ArgumentNullException.ThrowIfNull(type);

        var selection = Visit(node);

        if (selection is null)
        {
            return new SelectionSetNode([]);
        }

        return _mergeSelectionSetRewriter.Merge([new SelectionSetNode([selection])], type);
    }

    /// <summary>
    /// Turns the value selections into a selection set on the given type. Context paths add no
    /// selections, and a path whose object or list selection reads only contexts selects
    /// <c>__typename</c>.
    /// </summary>
    /// <param name="nodes">
    /// The value selections to convert.
    /// </param>
    /// <param name="type">
    /// The type the selection set is declared on.
    /// </param>
    /// <returns>
    /// The selection set, or a selection set without selections if the value selections only
    /// consist of context paths.
    /// </returns>
    public SelectionSetNode Rewrite(IEnumerable<IValueSelectionNode> nodes, ITypeDefinition type)
    {
        ArgumentNullException.ThrowIfNull(type);

        var selections = new List<ISelectionNode>();
        var hasNodes = false;

        foreach (var node in nodes)
        {
            hasNodes = true;

            if (Visit(node) is { } selection)
            {
                selections.Add(selection);
            }
        }

        if (!hasNodes)
        {
            throw new ArgumentException(
                "At least one value selection is required.");
        }

        if (selections.Count == 0)
        {
            return new SelectionSetNode([]);
        }

        return _mergeSelectionSetRewriter.Merge([new SelectionSetNode(selections)], type);
    }

    /// <summary>
    /// Turns the value selections into a single selection set without using a schema, so it can
    /// run before the schema is built. Unlike the schema-based overloads, it does not merge or
    /// remove duplicate selections. Context paths add no selections, and a path whose object or
    /// list selection reads only contexts selects <c>__typename</c>.
    /// </summary>
    /// <param name="nodes">
    /// The value selections to convert.
    /// </param>
    /// <returns>
    /// A selection set that represents the given value selections.
    /// </returns>
    public static SelectionSetNode Rewrite(IEnumerable<IValueSelectionNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var selections = new List<ISelectionNode>();

        foreach (var node in nodes)
        {
            if (Visit(node) is { } selection)
            {
                Flatten(selection, selections);
            }
        }

        return new SelectionSetNode(selections);
    }

    /// <summary>
    /// Turns the context paths of the value selections into one selection set per context name
    /// without using a schema. The selection sets contain no inline fragments without a type
    /// condition. Paths that do not start at a context are ignored, and duplicate selections are
    /// neither merged nor removed.
    /// </summary>
    /// <param name="nodes">
    /// The value selections to scan for context paths.
    /// </param>
    /// <returns>
    /// The selection sets keyed by context name.
    /// </returns>
    public static ImmutableDictionary<string, SelectionSetNode> RewriteContextPaths(
        IEnumerable<IValueSelectionNode> nodes)
    {
        ArgumentNullException.ThrowIfNull(nodes);

        var contexts = CollectContextSelections(nodes);
        var result = ImmutableDictionary.CreateBuilder<string, SelectionSetNode>();

        if (contexts is not null)
        {
            foreach (var (name, selections) in contexts)
            {
                result.Add(name, FlattenNested(new SelectionSetNode(selections)));
            }
        }

        return result.ToImmutable();
    }

    // Removes the inline fragments without a type condition at every depth and keeps the
    // fields and the type-conditioned inline fragments.
    private static void FlattenNested(ISelectionNode selection, List<ISelectionNode> selections)
    {
        switch (selection)
        {
            case InlineFragmentNode { TypeCondition: null } inlineFragment:
                foreach (var inner in inlineFragment.SelectionSet.Selections)
                {
                    FlattenNested(inner, selections);
                }

                break;

            case InlineFragmentNode inlineFragment:
                selections.Add(
                    inlineFragment.WithSelectionSet(
                        FlattenNested(inlineFragment.SelectionSet)));
                break;

            case FieldNode { SelectionSet: { } selectionSet } field:
                selections.Add(field.WithSelectionSet(FlattenNested(selectionSet)));
                break;

            default:
                selections.Add(selection);
                break;
        }
    }

    private static SelectionSetNode FlattenNested(SelectionSetNode selectionSet)
    {
        var selections = new List<ISelectionNode>();

        foreach (var selection in selectionSet.Selections)
        {
            FlattenNested(selection, selections);
        }

        return new SelectionSetNode(selections);
    }

    private static void Flatten(ISelectionNode selection, List<ISelectionNode> selections)
    {
        // An inline fragment without a type condition only groups selections, so we inline its
        // members to keep the resulting selection list flat. Type-conditioned inline fragments and
        // fields are preserved as-is.
        if (selection is InlineFragmentNode { TypeCondition: null } inlineFragment)
        {
            foreach (var inner in inlineFragment.SelectionSet.Selections)
            {
                Flatten(inner, selections);
            }

            return;
        }

        selections.Add(selection);
    }

    internal static bool IsParentContext(string name) => name is not "context";

    internal static Dictionary<string, List<ISelectionNode>>? CollectContextSelections(
        IEnumerable<IValueSelectionNode> nodes)
    {
        var reader = new DependencyReader(collectContexts: true);

        foreach (var node in nodes)
        {
            reader.Visit(node, null, null);
        }

        return reader.ContextSelections;
    }

    internal static ISelectionNode? Visit(IValueSelectionNode node)
    {
        var reader = new DependencyReader(collectContexts: false);
        var selection = reader.Visit(node, null, null);

        if (reader.ParentArguments is not { } arguments)
        {
            return selection;
        }

        if (selection is not null)
        {
            arguments.Insert(0, selection);
        }

        return Group(arguments);
    }

    private static ISelectionNode? Group(List<ISelectionNode> selections)
        => selections.Count == 0
            ? null
            : new InlineFragmentNode(null, null, [], new SelectionSetNode(selections));

    private static FieldNode CreateTypeNameSelection()
        => new(
            new HotChocolate.Language.NameNode(IntrospectionFieldNames.TypeName),
            null,
            [],
            [],
            null);

    private static ISelectionNode CreatePathSelection(PathNode path, ISelectionNode? selection)
    {
        var pathSelection = Visit(path.PathSegment, selection);

        if (path.TypeName is not null)
        {
            return new InlineFragmentNode(
                null,
                new NamedTypeNode(path.TypeName.Value),
                [],
                new SelectionSetNode([pathSelection]));
        }

        return pathSelection;
    }

    private static FieldNode Visit(PathSegmentNode pathSegment, ISelectionNode? selection)
    {
        var selectionSet =
            CreateSelectionSetNode(
                pathSegment.PathSegment is null
                    ? selection
                    : Visit(pathSegment.PathSegment, selection));

        if (selectionSet is not null && pathSegment.TypeName is { } typeName)
        {
            selectionSet = new SelectionSetNode([
                new InlineFragmentNode(
                    null,
                    new NamedTypeNode(typeName.Value),
                    [],
                    selectionSet)
            ]);
        }

        return new FieldNode(
            new HotChocolate.Language.NameNode(pathSegment.FieldName.Value),
            null,
            [],
            FieldSelectionMapValueNodeConverter.Convert(pathSegment.Arguments),
            selectionSet);

        static SelectionSetNode? CreateSelectionSetNode(ISelectionNode? selection)
            => selection is null ? null : new SelectionSetNode([selection]);
    }

    private ref struct DependencyReader(bool collectContexts)
    {
        public List<ISelectionNode>? ParentArguments { get; private set; }

        public Dictionary<string, List<ISelectionNode>>? ContextSelections { get; private set; }

        public ISelectionNode? Visit(
            IValueSelectionNode node,
            LambdaScope? scope,
            ISelectionNode? continuation)
        {
            switch (node)
            {
                case ChoiceValueSelectionNode choice:
                    return VisitBranches(choice.Branches, scope);

                case CoalesceValueSelectionNode coalesce:
                    return VisitBranches(coalesce.Branches, scope);

                case PathNode path:
                    return VisitPath(path, scope, continuation);

                case PathListValueSelectionNode list:
                    return VisitProjection(list.Path, list.ListValueSelection, scope);

                case PathObjectValueSelectionNode obj:
                    return VisitProjection(obj.Path, obj.ObjectValueSelection, scope);

                case ListValueSelectionNode list:
                    return Visit(list.ElementSelection, scope, null);

                case ObjectValueSelectionNode obj:
                    return VisitObject(obj, scope);

                case FunctionCallNode call:
                    var lambdaSelections = new List<ISelectionNode>();

                    foreach (var argument in call.Arguments)
                    {
                        VisitArgument(argument, scope, lambdaSelections);
                    }

                    if (continuation is not null)
                    {
                        lambdaSelections.Add(continuation);
                    }

                    return Visit(
                        call.Receiver,
                        scope,
                        lambdaSelections.Count switch
                        {
                            0 => null,
                            1 => lambdaSelections[0],
                            _ => Group(lambdaSelections)
                        });

                case FunctionCallPathNode path:
                    return Visit(path.Receiver, scope, ValueSelectionToSelectionSetRewriter.Visit(
                        path.PathSegment, continuation));

                case FunctionCallListValueSelectionNode list:
                    return Visit(
                        list.Receiver,
                        scope,
                        Visit(list.ListValueSelection, scope, null) ?? CreateTypeNameSelection());

                case FunctionCallObjectValueSelectionNode obj:
                    return Visit(
                        obj.Receiver,
                        scope,
                        Visit(obj.ObjectValueSelection, scope, null) ?? CreateTypeNameSelection());

                case LiteralValueSelectionNode:
                    return null;

                default:
                    throw new ArgumentOutOfRangeException(nameof(node));
            }
        }

        private ISelectionNode? VisitBranches(
            ImmutableArray<IValueSelectionNode> branches,
            LambdaScope? scope)
        {
            var selections = new List<ISelectionNode>();

            foreach (var branch in branches)
            {
                if (Visit(branch, scope, null) is { } selection)
                {
                    selections.Add(selection);
                }
            }

            return Group(selections);
        }

        private ISelectionNode? VisitProjection(
            PathNode path,
            IValueSelectionNode projection,
            LambdaScope? scope)
        {
            if (path.ContextName is { } name && collectContexts && IsParentContext(name.Value))
            {
                var selections = GetContextSelections(name.Value);
                var index = selections.Count;
                var nested = Visit(projection, scope, null) ?? CreateTypeNameSelection();
                selections.Insert(index, CreatePathSelection(path, nested));
                return null;
            }

            return VisitPath(
                path,
                scope,
                Visit(projection, scope, null) ?? CreateTypeNameSelection());
        }

        private ISelectionNode? VisitPath(
            PathNode path,
            LambdaScope? scope,
            ISelectionNode? continuation)
        {
            if (path.ContextName is { } name)
            {
                if (collectContexts && IsParentContext(name.Value))
                {
                    GetContextSelections(name.Value).Add(CreatePathSelection(path, continuation));
                }

                return null;
            }

            var segment = path.PathSegment;

            for (var binding = scope; binding is not null; binding = binding.Enclosing)
            {
                if (segment.FieldName.Value.Equals(binding.Parameter, StringComparison.Ordinal))
                {
                    var selection = segment.PathSegment is { } member
                        ? ValueSelectionToSelectionSetRewriter.Visit(member, continuation)
                        : continuation;

                    if (selection is not null)
                    {
                        binding.Selections.Add(segment.TypeName is { } typeName
                            ? new InlineFragmentNode(
                                null,
                                new NamedTypeNode(typeName.Value),
                                [],
                                new SelectionSetNode([selection]))
                            : selection);
                    }

                    return null;
                }
            }

            return CreatePathSelection(path, continuation);
        }

        private ISelectionNode? VisitObject(ObjectValueSelectionNode node, LambdaScope? scope)
        {
            var selections = new List<ISelectionNode>();

            foreach (var field in node.Fields)
            {
                if (field.ValueSelection is null)
                {
                    selections.Add(
                        new FieldNode(
                            new HotChocolate.Language.NameNode(field.Name.Value),
                            null,
                            [],
                            FieldSelectionMapValueNodeConverter.Convert(field.Arguments),
                            null));
                }
                else if (Visit(field.ValueSelection, scope, null) is { } selection)
                {
                    selections.Add(selection);
                }
            }

            return Group(selections);
        }

        private void VisitArgument(
            IFunctionArgumentNode argument,
            LambdaScope? scope,
            List<ISelectionNode> receiverSelections)
        {
            switch (argument)
            {
                case LambdaNode lambda:
                    VisitArgument(
                        lambda.Body,
                        new LambdaScope(lambda.Parameter.Value, receiverSelections, scope),
                        receiverSelections);
                    break;

                case IValueSelectionNode value:
                    if (Visit(value, scope, null) is { } selection && !collectContexts)
                    {
                        (ParentArguments ??= []).Add(selection);
                    }

                    break;

                case FunctionArgumentListNode list:
                    foreach (var item in list.Items)
                    {
                        VisitArgument(item, scope, receiverSelections);
                    }

                    break;

                case FunctionArgumentObjectNode obj:
                    foreach (var field in obj.Fields)
                    {
                        VisitArgument(field.Value, scope, receiverSelections);
                    }

                    break;

                case HotChocolate.Fusion.Language.IValueNode:
                    break;

                default:
                    throw new ArgumentOutOfRangeException(nameof(argument));
            }
        }

        private List<ISelectionNode> GetContextSelections(string name)
        {
            ContextSelections ??= [with(StringComparer.Ordinal)];

            if (!ContextSelections.TryGetValue(name, out var selections))
            {
                selections = [];
                ContextSelections.Add(name, selections);
            }

            return selections;
        }
    }

    private sealed record LambdaScope(
        string Parameter,
        List<ISelectionNode> Selections,
        LambdaScope? Enclosing);
}
