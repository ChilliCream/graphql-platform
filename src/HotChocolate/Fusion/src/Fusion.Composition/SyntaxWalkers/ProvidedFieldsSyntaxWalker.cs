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
            case LiteralValueSelectionNode literal:
                Visit(literal.Value, context);
                break;

            case ObjectValueNode literalObject:
                foreach (var field in literalObject.Fields)
                {
                    CollectField(field.Name.Value, field.Value, context);
                }

                break;

            case ListValueNode literalList:
                foreach (var item in literalList.Items)
                {
                    Visit(item, context);
                }

                break;

            case FunctionArgumentObjectNode argumentObject:
                foreach (var field in argumentObject.Fields)
                {
                    CollectField(field.Name.Value, field.Value, context);
                }

                break;

            case FunctionArgumentListNode argumentList:
                foreach (var item in argumentList.Items)
                {
                    Visit(item, context);
                }

                break;

            case ObjectValueSelectionNode objectSelection:
                foreach (var fieldSelection in objectSelection.Fields)
                {
                    CollectField(fieldSelection.Name.Value, fieldSelection.ValueSelection, context);
                }

                break;

            // Unlike any other function, match returns one of its arguments.
            case FunctionCallNode { Name.Value: "match" } match:
                foreach (var argument in match.Arguments)
                {
                    // An arm has exactly two items, a list of any other length is no arm.
                    // An arm that holds only fixed values is parsed as a list value.
                    switch (argument)
                    {
                        case FunctionArgumentListNode { Items: [_, var result] }:
                            CollectMatchResult(result, context);
                            break;

                        case ListValueNode { Items: [_, var result] }:
                            CollectMatchResult(result, context);
                            break;
                    }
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

    /// <summary>
    /// Reads the literals that the result of a <c>match</c> can be. Any other value is not
    /// read, like the result of every other function.
    /// </summary>
    private void CollectMatchResult(IFieldSelectionMapSyntaxNode result, Context context)
    {
        switch (result)
        {
            case IValueNode
                or LiteralValueSelectionNode
                or FunctionArgumentObjectNode
                or FunctionCallNode { Name.Value: "match" }:
                Visit(result, context);
                break;

            case FunctionArgumentListNode
                or CoalesceValueSelectionNode
                or ChoiceValueSelectionNode:
                foreach (var child in result.GetNodes())
                {
                    CollectMatchResult(child, context);
                }

                break;
        }
    }

    private void CollectField(string name, IFieldSelectionMapSyntaxNode? value, Context context)
    {
        switch (context.Type)
        {
            case MutableObjectTypeDefinition objectType:
                CollectField(objectType, name, value, context);
                break;

            case MutableInterfaceTypeDefinition interfaceType:
                CollectField(interfaceType, name, value, context);

                foreach (var type in context.Schema.Types)
                {
                    if (type is MutableComplexTypeDefinition implementingType
                        && implementingType.IsImplementing(interfaceType.Name))
                    {
                        CollectField(implementingType, name, value, context);
                    }
                }

                break;

            case MutableUnionTypeDefinition unionType:
                foreach (var memberType in unionType.Types)
                {
                    CollectField(memberType, name, value, context);
                }

                break;
        }
    }

    private void CollectField(
        MutableComplexTypeDefinition declaringType,
        string name,
        IFieldSelectionMapSyntaxNode? value,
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

        if (value is not null)
        {
            Visit(
                value,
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
