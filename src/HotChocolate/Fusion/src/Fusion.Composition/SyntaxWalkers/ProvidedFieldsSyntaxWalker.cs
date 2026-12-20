using System.Collections.Immutable;
using HotChocolate.Fusion.ApolloConnect.Mapping;
using HotChocolate.Fusion.Connectors;
using HotChocolate.Fusion.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.SyntaxWalkers;

/// <summary>
/// Collects the fields that the selection of a connector provides on the type that the
/// connected field returns. For an abstract type, the fields of its possible types are included.
/// </summary>
internal sealed class ProvidedFieldsSyntaxWalker()
    : FieldSelectionMapSyntaxVisitor<ProvidedFieldsSyntaxWalker.Context>(Skip)
{
    public static readonly ProvidedFieldsSyntaxWalker Instance = new();

    /// <summary>
    /// Lists the fields that a parsed connector selection provides, in the order they are found.
    /// </summary>
    /// <param name="schema">
    /// The schema that declares the types.
    /// </param>
    /// <param name="selection">
    /// The parsed selection of the connector.
    /// </param>
    /// <param name="type">
    /// The type that the connected field returns.
    /// </param>
    /// <returns>
    /// The provided fields, each with the provided field it is selected under.
    /// </returns>
    public ImmutableArray<ConnectorProvidedField> Collect(
        MutableSchemaDefinition schema,
        IValueSelectionNode selection,
        ITypeDefinition type)
    {
        var provided = new List<ConnectorProvidedField>();
        Visit(selection, new Context(schema, type, null, provided));
        return [.. provided];
    }

    protected override ISyntaxVisitorAction Enter(
        ObjectValueSelectionNode selectionNode,
        Context context)
    {
        foreach (var fieldSelection in selectionNode.Fields)
        {
            CollectField(fieldSelection.Name.Value, fieldSelection.ValueSelection, context);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(FunctionCallNode node, Context context)
    {
        ApolloMappingConverter.ForEachOrderedMergeContribution(
            node,
            (Walker: this, Context: context),
            static (key, value, state) => state.Walker.CollectField(key, value, state.Context));

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        PathObjectValueSelectionNode node,
        Context context)
    {
        Visit(node.ObjectValueSelection, node, context);
        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(PathListValueSelectionNode node, Context context)
    {
        Visit(node.ListValueSelection, node, context);
        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        ListValueSelectionNode selectionNode,
        Context context)
    {
        Visit(selectionNode.ElementSelection, selectionNode, context);
        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(ChoiceValueSelectionNode node, Context context)
    {
        foreach (var branch in node.Branches)
        {
            Visit(branch, node, context);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(CoalesceValueSelectionNode node, Context context)
    {
        foreach (var branch in node.Branches)
        {
            Visit(branch, node, context);
        }

        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionCallObjectValueSelectionNode node,
        Context context)
    {
        Visit(node.ObjectValueSelection, node, context);
        return Skip;
    }

    protected override ISyntaxVisitorAction Enter(
        FunctionCallListValueSelectionNode node,
        Context context)
    {
        Visit(node.ListValueSelection, node, context);
        return Skip;
    }

    private void CollectField(string name, IValueSelectionNode? valueSelection, Context context)
    {
        foreach (var declaringType in GetTypesWithFields(context.Schema, context.Type))
        {
            if (!declaringType.Fields.TryGetField(name, out var field))
            {
                continue;
            }

            var providedField = new ConnectorProvidedField(
                context.Type,
                declaringType,
                field,
                context.Parent);
            context.Provided.Add(providedField);

            if (valueSelection is not null)
            {
                Visit(
                    valueSelection,
                    context with { Type = field.Type.AsTypeDefinition(), Parent = providedField });
            }
        }
    }

    private static IEnumerable<MutableComplexTypeDefinition> GetTypesWithFields(
        MutableSchemaDefinition schema,
        ITypeDefinition type)
    {
        switch (type)
        {
            case MutableObjectTypeDefinition objectType:
                yield return objectType;
                break;

            case MutableInterfaceTypeDefinition interfaceType:
                yield return interfaceType;

                foreach (var implementingType in
                    schema.Types.OfType<MutableComplexTypeDefinition>())
                {
                    if (implementingType.IsImplementing(interfaceType.Name))
                    {
                        yield return implementingType;
                    }
                }

                break;

            case MutableUnionTypeDefinition unionType:
                foreach (var memberType in unionType.Types)
                {
                    yield return memberType;
                }

                break;
        }
    }

    /// <summary>
    /// The state of a walk: the type that the current selection is read on, the provided field
    /// it is selected under, and the list that receives the provided fields.
    /// </summary>
    internal readonly record struct Context(
        MutableSchemaDefinition Schema,
        ITypeDefinition Type,
        ConnectorProvidedField? Parent,
        List<ConnectorProvidedField> Provided);
}
