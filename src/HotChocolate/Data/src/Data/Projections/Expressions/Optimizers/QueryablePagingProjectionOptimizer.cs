using HotChocolate.Execution;
using HotChocolate.Execution.Processing;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using HotChocolate.Types.Pagination;
using static HotChocolate.Data.Projections.WellKnownProjectionFields;

namespace HotChocolate.Data.Projections.Handlers;

public sealed class QueryablePagingProjectionOptimizer : IProjectionOptimizer
{
    public bool CanHandle(Selection field)
        => field is { DeclaringType: IPageType, Field.Name: "edges" or "items" or "nodes" };

    public Selection RewriteSelection(
        SelectionSetOptimizerContext context,
        Selection selection)
    {
        // The selection optimizer will also process the field we just added
        // we have to avoid processing this field twice.
        if (context.ContainsResponseName(CombinedEdgeField))
        {
            return selection;
        }

        if (context.TypeContext is not IPageType pageType)
        {
            throw ThrowHelper.PagingProjectionOptimizer_NotAPagingField(
                selection.DeclaringType,
                selection.Field);
        }

        var (fieldName, nodesField) = TryGetObjectField(pageType);

        var combinedSelection =
            CreateCombinedSelection(
                context,
                selection,
                nodesField,
                CollectSelection(context, fieldName));

        context.AddSelection(combinedSelection);

        return selection;
    }

    private static Selection CreateCombinedSelection(
        SelectionSetOptimizerContext context,
        Selection selection,
        ObjectField nodesField,
        FieldSelectionNode[] combinedFields)
    {
        return new Selection(
            context.NewSelectionId(),
            CombinedEdgeField,
            SelectionPath.Root,
            nodesField,
            combinedFields,
            [],
            isProjectionRequirement: false,
            isInternal: true,
            arguments: selection.Arguments,
            resolverPipeline: static _ => default);
    }

    private static FieldSelectionNode CreateCombinedField(
        string fieldName,
        FieldSelectionNode source,
        IReadOnlyList<ISelectionNode> selections)
    {
        var combinedField = new FieldNode(
            null,
            new NameNode(fieldName),
            new NameNode(CombinedEdgeField),
            Array.Empty<DirectiveNode>(),
            Array.Empty<ArgumentNode>(),
            new SelectionSetNode(selections));

        return new FieldSelectionNode(combinedField, source.PathConditionFlags);
    }

    private static (string filedName, ObjectField field) TryGetObjectField(IPageType type)
    {
        if (type.Fields.FirstOrDefault(x => x.Name == "nodes") is ObjectField nodes)
        {
            return ("nodes", nodes);
        }

        if (type.Fields.FirstOrDefault(x => x.Name == "items") is ObjectField items)
        {
            return ("items", items);
        }

        throw new GraphQLException(
            ErrorHelper.ProjectionVisitor_NodeFieldWasNotFound(type));
    }

    private static FieldSelectionNode[] CollectSelection(
        SelectionSetOptimizerContext context,
        string fieldName)
    {
        var combinedFields = new List<FieldSelectionNode>();

        CollectSelectionOfNodes(context, fieldName, combinedFields);
        CollectSelectionOfItems(context, fieldName, combinedFields);
        CollectSelectionOfEdges(context, fieldName, combinedFields);

        return combinedFields.ToArray();
    }

    private static void CollectSelectionOfEdges(
        SelectionSetOptimizerContext context,
        string fieldName,
        List<FieldSelectionNode> combinedFields)
    {
        if (context.Selections.FirstOrDefault(t => t.Field.Name == "edges") is { } edgeSelection)
        {
            foreach (var fieldNode in edgeSelection.SyntaxNodes)
            {
                var selections = new List<ISelectionNode>();

                foreach (var edgeSubField in fieldNode.Node.SelectionSet!.Selections)
                {
                    if (edgeSubField is FieldNode edgeSubFieldNode
                        && edgeSubFieldNode.Name.Value is "node"
                        && edgeSubFieldNode.SelectionSet?.Selections is not null)
                    {
                        var nodeSelections = new List<ISelectionNode>();

                        foreach (var nodeField in edgeSubFieldNode.SelectionSet.Selections)
                        {
                            nodeSelections.Add(
                                s_cloneSelectionSetRewriter.Rewrite(nodeField) ??
                                throw new SyntaxNodeCannotBeNullException(nodeField));
                        }

                        selections.Add(
                            new InlineFragmentNode(
                                null,
                                null,
                                edgeSubFieldNode.Directives,
                                new SelectionSetNode(nodeSelections)));
                    }
                }

                combinedFields.Add(CreateCombinedField(fieldName, fieldNode, selections));
            }
        }
    }

    private static void CollectSelectionOfItems(
        SelectionSetOptimizerContext context,
        string fieldName,
        List<FieldSelectionNode> combinedFields)
    {
        if (context.Selections.FirstOrDefault(x => x.Field.Name == "items") is { } itemSelection)
        {
            foreach (var fieldNode in itemSelection.SyntaxNodes)
            {
                var selections = new List<ISelectionNode>();

                foreach (var nodeField in fieldNode.Node.SelectionSet!.Selections)
                {
                    selections.Add(
                        s_cloneSelectionSetRewriter.Rewrite(nodeField) ??
                        throw new SyntaxNodeCannotBeNullException(nodeField));
                }

                combinedFields.Add(CreateCombinedField(fieldName, fieldNode, selections));
            }
        }
    }

    private static void CollectSelectionOfNodes(
        SelectionSetOptimizerContext context,
        string fieldName,
        List<FieldSelectionNode> combinedFields)
    {
        if (context.Selections.FirstOrDefault(x => x.Field.Name == "nodes") is { } nodeSelection)
        {
            foreach (var fieldNode in nodeSelection.SyntaxNodes)
            {
                var selections = new List<ISelectionNode>();

                foreach (var nodeField in fieldNode.Node.SelectionSet!.Selections)
                {
                    selections.Add(
                        s_cloneSelectionSetRewriter.Rewrite(nodeField) ??
                        throw new SyntaxNodeCannotBeNullException(nodeField));
                }

                combinedFields.Add(CreateCombinedField(fieldName, fieldNode, selections));
            }
        }
    }

    private static readonly ISyntaxRewriter<object?> s_cloneSelectionSetRewriter =
        SyntaxRewriter.Create(
            n => n.Kind is SyntaxKind.SelectionSet
                ? new SelectionSetNode(((SelectionSetNode)n).Selections)
                : n);

    public static QueryablePagingProjectionOptimizer Create(ProjectionProviderContext _) => new();
}
