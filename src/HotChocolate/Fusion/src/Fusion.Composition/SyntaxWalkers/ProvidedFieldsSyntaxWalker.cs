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
        IFieldSelectionMapSyntaxNode node,
        Context context)
    {
        switch (node)
        {
            case ObjectValueSelectionNode objectSelection:
                foreach (var fieldSelection in objectSelection.Fields)
                {
                    CollectField(fieldSelection.Name.Value, fieldSelection.ValueSelection, context);
                }

                break;

            case FunctionCallNode call:
                ApolloMappingConverter.ForEachGeneratedContribution(
                    call,
                    (Walker: this, Context: context),
                    static (key, value, state) =>
                    {
                        if (key is not null)
                        {
                            state.Walker.CollectField(key, value, state.Context);
                        }
                        else if (value is not null)
                        {
                            state.Walker.Visit(value, state.Context);
                        }
                    });
                break;

            case PathObjectValueSelectionNode pathObjectSelection:
                Visit(pathObjectSelection.ObjectValueSelection, context);
                break;

            case PathListValueSelectionNode pathListSelection:
                Visit(pathListSelection.ListValueSelection, context);
                break;

            case ListValueSelectionNode listSelection:
                Visit(listSelection.ElementSelection, context);
                break;

            case ChoiceValueSelectionNode choiceSelection:
                foreach (var branch in choiceSelection.Branches)
                {
                    Visit(branch, context);
                }

                break;

            case CoalesceValueSelectionNode coalesce:
                foreach (var branch in coalesce.Branches)
                {
                    Visit(branch, context);
                }

                break;

            case FunctionCallObjectValueSelectionNode callObject:
                Visit(callObject.ObjectValueSelection, context);
                break;

            case FunctionCallListValueSelectionNode callList:
                Visit(callList.ListValueSelection, context);
                break;
        }

        return Skip;
    }

    private void CollectField(string name, IValueSelectionNode? valueSelection, Context context)
    {
        switch (context.Type)
        {
            case MutableObjectTypeDefinition objectType:
                CollectField(objectType, name, valueSelection, context);
                break;

            case MutableInterfaceTypeDefinition interfaceType:
                CollectField(interfaceType, name, valueSelection, context);

                foreach (var type in context.Schema.Types)
                {
                    if (type is MutableComplexTypeDefinition implementingType
                        && implementingType.IsImplementing(interfaceType.Name))
                    {
                        CollectField(implementingType, name, valueSelection, context);
                    }
                }

                break;

            case MutableUnionTypeDefinition unionType:
                foreach (var memberType in unionType.Types)
                {
                    CollectField(memberType, name, valueSelection, context);
                }

                break;
        }
    }

    private void CollectField(
        MutableComplexTypeDefinition declaringType,
        string name,
        IValueSelectionNode? valueSelection,
        Context context)
    {
        if (!declaringType.Fields.TryGetField(name, out var field))
        {
            return;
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
