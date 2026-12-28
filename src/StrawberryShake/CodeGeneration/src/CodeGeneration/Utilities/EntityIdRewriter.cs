using HotChocolate;
using HotChocolate.Language;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using StrawberryShake.CodeGeneration.Extensions;

namespace StrawberryShake.CodeGeneration.Utilities;

internal sealed class EntityIdRewriter : SyntaxRewriter<EntityIdRewriter.Context>
{
    protected override OperationDefinitionNode RewriteOperationDefinition(
        OperationDefinitionNode node,
        Context context)
    {
        context.Nodes.Push(node);
        context.Types.Push(context.Schema.GetOperationType(node.Operation));
        node = base.RewriteOperationDefinition(node, context)!;
        context.Types.Pop();
        context.Nodes.Pop();
        return node;
    }

    protected override FieldNode RewriteField(
        FieldNode node,
        Context context)
    {
        if (node.Name.Value.Equals(WellKnownNames.TypeName))
        {
            return node;
        }

        var field = ((IComplexTypeDefinition)context.Types.Peek()).Fields[node.Name.Value];

        if (field.Type.NamedType().IsLeafType())
        {
            return node;
        }

        context.Nodes.Push(node);
        context.Types.Push(field.Type.NamedType());
        node = base.RewriteField(node, context)!;
        context.Types.Pop();
        context.Nodes.Pop();
        return node;
    }

    protected override InlineFragmentNode RewriteInlineFragment(
        InlineFragmentNode node,
        Context context)
    {
        context.Nodes.Push(node);
        context.Types.Push(node.TypeCondition is null
            ? context.Types.Peek()
            : context.Schema.Types.GetType<ITypeDefinition>(node.TypeCondition.Name.Value));
        node = base.RewriteInlineFragment(node, context)!;
        context.Types.Pop();
        context.Nodes.Pop();
        return node;
    }

    protected override FragmentDefinitionNode RewriteFragmentDefinition(
        FragmentDefinitionNode node,
        Context context)
    {
        context.Nodes.Push(node);
        context.Types.Push(context.Schema.Types.GetType<ITypeDefinition>(node.TypeCondition.Name.Value));
        node = base.RewriteFragmentDefinition(node, context)!;
        context.Types.Pop();
        context.Nodes.Pop();
        return node;
    }

    protected override SelectionSetNode RewriteSelectionSet(
        SelectionSetNode node,
        Context context)
    {
        var current = base.RewriteSelectionSet(node, context)!;

        if (context.Nodes.Peek() is FieldNode or OperationDefinitionNode)
        {
            var type = context.Types.Peek();
            var possibleTypes = context.Schema.GetPossibleTypes(type);
            if (type is IInterfaceTypeDefinition interfaceType
                && GetSharedKey(interfaceType, possibleTypes) is { } key)
            {
                if (current.Selections.OfType<FieldNode>().Any(
                    f => IsSimpleField(f) && f.Name.Value == key.Name.Value))
                {
                    return current;
                }

                return current.WithSelections([.. current.Selections, key]);
            }

            var selections = current.Selections.ToList();

            foreach (var objectType in possibleTypes)
            {
                if (objectType.IsEntity())
                {
                    var entityDefinition = objectType.GetEntityDefinition();
                    List<ISelectionNode> fields = [];

                    foreach (var selection in entityDefinition.Selections)
                    {
                        fields.Add(selection);
                    }

                    selections.Add(new InlineFragmentNode(
                        null,
                        new NamedTypeNode(objectType.Name),
                        new List<DirectiveNode>(),
                        new SelectionSetNode(fields)));
                }
            }

            current = current.WithSelections(selections);
        }

        return current;
    }

    private static FieldNode? GetSharedKey(
        IInterfaceTypeDefinition interfaceType,
        IEnumerable<IObjectTypeDefinition> possibleTypes)
    {
        FieldNode? key = null;
        IOutputFieldDefinition? interfaceField = null;
        foreach (var type in possibleTypes)
        {
            if (!type.IsEntity()
                || type.GetEntityDefinition().Selections is not [FieldNode field]
                || !IsSimpleField(field)
                || (key is not null && field.Name.Value != key.Name.Value))
            {
                return null;
            }

            if (interfaceField is null
                && (!interfaceType.Fields.TryGetField(field.Name.Value, out interfaceField)
                    || interfaceField.Arguments.Count != 0
                    || !interfaceField.Type.NamedType().IsLeafType()))
            {
                return null;
            }

            if (!type.Fields.TryGetField(field.Name.Value, out var concreteField)
                || !concreteField.Type.Equals(interfaceField.Type, TypeComparison.Structural))
            {
                return null;
            }

            key = field;
        }

        return key;
    }

    private static bool IsSimpleField(FieldNode field)
        => field is { Alias: null, Arguments.Count: 0, Directives.Count: 0, SelectionSet: null };

    public static DocumentNode Rewrite(DocumentNode document, ISchemaDefinition schema)
    {
        var rewriter = new EntityIdRewriter();
        return rewriter.RewriteDocument(document, new Context(schema))!;
    }

    public sealed class Context(ISchemaDefinition schema)
    {
        public ISchemaDefinition Schema { get; } = schema;

        public Stack<ITypeDefinition> Types { get; } = new();

        public Stack<ISyntaxNode> Nodes { get; } = new();
    }
}
