using System.Text.Json;
using HotChocolate.Execution;
using HotChocolate.Fusion.Execution.Nodes;
using HotChocolate.Fusion.Text.Json;
using HotChocolate.Fusion.Types;
using HotChocolate.Language;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Execution;

internal sealed class NullConditionVariableException(string variableName)
    : Exception($"The variable {variableName} must not be null.");

internal static class NullConditionVariableHandler
{
    private enum DirectiveEvaluation
    {
        Included,
        Excluded,
        Invalid
    }

    public static IVariableValueCollection SanitizeVariables(
        Operation operation,
        IVariableValueCollection variables)
    {
        Dictionary<string, bool>? replacements = null;

        foreach (var condition in operation.IncludeConditions)
        {
            if (condition.Include is { } include
                && variables.TryGetValue<NullValueNode>(include, out _))
            {
                (replacements ??= new Dictionary<string, bool>(StringComparer.Ordinal))[include] = false;
            }

            if (condition.Skip is { } skip
                && variables.TryGetValue<NullValueNode>(skip, out _))
            {
                (replacements ??= new Dictionary<string, bool>(StringComparer.Ordinal)).TryAdd(skip, true);
            }
        }

        if (replacements is null)
        {
            return variables;
        }

        var coercedValues = new Dictionary<string, VariableValue>(StringComparer.Ordinal);

        foreach (var value in variables)
        {
            if (value.Value is NullValueNode
                && replacements.TryGetValue(value.Name, out var excludingValue))
            {
                coercedValues[value.Name] = new VariableValue(
                    value.Name,
                    value.Type,
                    excludingValue ? BooleanValueNode.True : BooleanValueNode.False);
            }
            else
            {
                coercedValues[value.Name] = value;
            }
        }

        return new VariableValueCollection(coercedValues);
    }

    public static bool HasRootInvalidCondition(
        Operation operation,
        IVariableValueCollection variables)
    {
        CollectChildSelectionSets(
            [operation.Definition.SelectionSet],
            operation.RootType,
            operation.Schema,
            variables,
            collectChildren: false,
            out var directiveName,
            out _);

        return directiveName is not null;
    }

    public static bool FinalizeResult(
        CompositeResultElement current,
        IReadOnlyList<SelectionSetNode> selectionSets,
        Operation operation,
        IVariableValueCollection variables,
        Func<CompositeResultElement, IError, bool> rejectInvalidCondition)
    {
        if (current.IsNullOrInvalidated || current.IsNullMarker)
        {
            return true;
        }

        switch (current.ValueKind)
        {
            case JsonValueKind.Object:
                if (current.SelectionSet is not { } resultSelectionSet)
                {
                    return true;
                }

                var childSelectionSets = CollectChildSelectionSets(
                    selectionSets,
                    resultSelectionSet.Type,
                    operation.Schema,
                    variables,
                    collectChildren: true,
                    out var directiveName,
                    out var variableName);

                if (directiveName is not null)
                {
                    return rejectInvalidCondition(
                        current,
                        ErrorHelper.NullConditionVariable(directiveName, variableName!));
                }

                if (childSelectionSets is null)
                {
                    return true;
                }

                foreach (var property in current.EnumerateObject())
                {
                    var field = property.Value;

                    if (field.IsInternal || property.Selection is not { } selection)
                    {
                        continue;
                    }

                    if (childSelectionSets.TryGetValue(selection.ResponseName, out var nested)
                        && !FinalizeResult(field, nested, operation, variables, rejectInvalidCondition))
                    {
                        return false;
                    }

                    if (current.IsNullOrInvalidated)
                    {
                        return true;
                    }
                }

                return true;

            case JsonValueKind.Array:
                foreach (var element in current.EnumerateArray())
                {
                    if (!FinalizeResult(element, selectionSets, operation, variables, rejectInvalidCondition))
                    {
                        return false;
                    }

                    if (current.IsNullOrInvalidated)
                    {
                        return true;
                    }
                }

                return true;

            default:
                return true;
        }
    }

    private static Dictionary<string, List<SelectionSetNode>>? CollectChildSelectionSets(
        IReadOnlyList<SelectionSetNode> selectionSets,
        IComplexTypeDefinition typeContext,
        ISchemaDefinition schema,
        IVariableValueCollection variables,
        bool collectChildren,
        out string? directiveName,
        out string? variableName)
    {
        Dictionary<string, List<SelectionSetNode>>? childSelectionSets = null;

        for (var i = 0; i < selectionSets.Count; i++)
        {
            if (!CollectSelections(
                selectionSets[i].Selections,
                typeContext,
                schema,
                variables,
                collectChildren,
                ref childSelectionSets,
                out directiveName,
                out variableName))
            {
                return null;
            }
        }

        directiveName = null;
        variableName = null;
        return childSelectionSets;
    }

    private static bool CollectSelections(
        IReadOnlyList<ISelectionNode> selections,
        IComplexTypeDefinition typeContext,
        ISchemaDefinition schema,
        IVariableValueCollection variables,
        bool collectChildren,
        ref Dictionary<string, List<SelectionSetNode>>? childSelectionSets,
        out string? directiveName,
        out string? variableName)
    {
        for (var i = 0; i < selections.Count; i++)
        {
            var selection = selections[i];

            if (selection is FieldNode fieldNode)
            {
                var status = EvaluateDirectives(
                    fieldNode.Directives,
                    variables,
                    out directiveName,
                    out variableName);

                if (status is DirectiveEvaluation.Invalid)
                {
                    return false;
                }

                if (status is DirectiveEvaluation.Included
                    && collectChildren
                    && fieldNode.SelectionSet is { } childSelectionSet)
                {
                    var responseName = fieldNode.Alias?.Value ?? fieldNode.Name.Value;
                    childSelectionSets ??= new Dictionary<string, List<SelectionSetNode>>(StringComparer.Ordinal);

                    if (!childSelectionSets.TryGetValue(responseName, out var list))
                    {
                        list = [];
                        childSelectionSets.Add(responseName, list);
                    }

                    list.Add(childSelectionSet);
                }
            }
            else if (selection is InlineFragmentNode inlineFragmentNode)
            {
                var status = EvaluateDirectives(
                    inlineFragmentNode.Directives,
                    variables,
                    out directiveName,
                    out variableName);

                if (status is DirectiveEvaluation.Invalid)
                {
                    return false;
                }

                if (status is DirectiveEvaluation.Included
                    && DoesTypeApply(inlineFragmentNode.TypeCondition, typeContext, schema)
                    && !CollectSelections(
                        inlineFragmentNode.SelectionSet.Selections,
                        typeContext,
                        schema,
                        variables,
                        collectChildren,
                        ref childSelectionSets,
                        out directiveName,
                        out variableName))
                {
                    return false;
                }
            }
        }

        directiveName = null;
        variableName = null;
        return true;
    }

    private static DirectiveEvaluation EvaluateDirectives(
        IReadOnlyList<DirectiveNode> directives,
        IVariableValueCollection variables,
        out string? directiveName,
        out string? variableName)
    {
        if (directives.Count == 0)
        {
            directiveName = null;
            variableName = null;
            return DirectiveEvaluation.Included;
        }

        DirectiveNode? skipDirective = null;
        DirectiveNode? includeDirective = null;

        for (var i = 0; i < directives.Count; i++)
        {
            var directive = directives[i];
            var name = directive.Name.Value;

            if (name.Equals(DirectiveNames.Skip.Name, StringComparison.Ordinal))
            {
                skipDirective = directive;
            }
            else if (name.Equals(DirectiveNames.Include.Name, StringComparison.Ordinal))
            {
                includeDirective = directive;
            }
        }

        if (skipDirective is not null)
        {
            if (!TryEvaluateIfArgument(skipDirective, variables, out var skipValue, out variableName))
            {
                directiveName = DirectiveNames.Skip.Name;
                return DirectiveEvaluation.Invalid;
            }

            if (skipValue)
            {
                directiveName = null;
                variableName = null;
                return DirectiveEvaluation.Excluded;
            }
        }

        if (includeDirective is not null)
        {
            if (!TryEvaluateIfArgument(includeDirective, variables, out var includeValue, out variableName))
            {
                directiveName = DirectiveNames.Include.Name;
                return DirectiveEvaluation.Invalid;
            }

            if (!includeValue)
            {
                directiveName = null;
                variableName = null;
                return DirectiveEvaluation.Excluded;
            }
        }

        directiveName = null;
        variableName = null;
        return DirectiveEvaluation.Included;
    }

    private static bool TryEvaluateIfArgument(
        DirectiveNode directive,
        IVariableValueCollection variables,
        out bool value,
        out string? variableName)
    {
        if (directive.Arguments.Count == 1)
        {
            var argumentValue = directive.Arguments[0].Value;

            if (argumentValue is BooleanValueNode booleanValue)
            {
                value = booleanValue.Value;
                variableName = null;
                return true;
            }

            if (argumentValue is VariableNode variable)
            {
                var name = variable.Name.Value;

                if (variables.TryGetValue<BooleanValueNode>(name, out var coerced))
                {
                    value = coerced.Value;
                    variableName = null;
                    return true;
                }

                value = false;
                variableName = name;
                return false;
            }
        }

        value = true;
        variableName = null;
        return true;
    }

    private static bool DoesTypeApply(
        NamedTypeNode? typeCondition,
        IComplexTypeDefinition typeContext,
        ISchemaDefinition schema)
    {
        if (typeCondition is null)
        {
            return true;
        }

        if (typeCondition.Name.Value.Equals(typeContext.Name, StringComparison.Ordinal))
        {
            return true;
        }

        if (schema is FusionSchemaDefinition fusionSchema
            ? fusionSchema.Types.TryGetType(typeCondition.Name.Value, allowInaccessibleFields: true, out var type)
            : schema.Types.TryGetType(typeCondition.Name.Value, out type))
        {
            return type.IsAssignableFrom(typeContext);
        }

        return false;
    }
}
