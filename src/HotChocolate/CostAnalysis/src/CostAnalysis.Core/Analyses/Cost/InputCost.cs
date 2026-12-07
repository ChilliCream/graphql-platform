using HotChocolate.Language;

namespace HotChocolate.CostAnalysis;

/// <summary>
/// Computes the cost of supplied input values from schema index metadata.
/// </summary>
internal static class InputCost
{
    /// <summary>
    /// Computes one argument or input field's own weight and nested value cost.
    /// </summary>
    public static double Compute(
        CostSchemaIndex schemaIndex,
        InputValueMetadata definition,
        IValueNode? suppliedValue,
        ICostVariableValues? variableValues)
    {
        var cache = new VariableValueCostCache();

        return Compute(schemaIndex, definition, suppliedValue, variableValues, ref cache);
    }

    /// <summary>
    /// Computes one argument or input field's own weight and nested value cost, reading and
    /// recording the cost of list and object variable values in <paramref name="cache"/>.
    /// </summary>
    public static double Compute(
        CostSchemaIndex schemaIndex,
        InputValueMetadata definition,
        IValueNode? suppliedValue,
        ICostVariableValues? variableValues,
        ref VariableValueCostCache cache)
    {
        if (!TryResolveValue(
            definition,
            suppliedValue,
            variableValues,
            out var value,
            out var variableName,
            out var staticShape))
        {
            return 0.0;
        }

        if (staticShape)
        {
            return definition.Weight + schemaIndex.GetInputObjectStaticShape(definition.TypeName);
        }

        return definition.Weight + (variableName is not null && value is not null
            ? ComputeVariableValue(
                schemaIndex,
                definition.TypeName,
                variableName,
                value,
                variableValues!,
                ref cache)
            : ComputeValue(schemaIndex, definition.TypeName, value!, variableValues, ref cache));
    }

    private static bool TryResolveValue(
        InputValueMetadata definition,
        IValueNode? suppliedValue,
        ICostVariableValues? variableValues,
        out IValueNode? value,
        out string? variableName,
        out bool staticShape)
    {
        variableName = null;
        staticShape = false;

        if (suppliedValue is not VariableNode variable)
        {
            value = suppliedValue ?? definition.DefaultValue;
            return value is not null;
        }

        if (variableValues is null)
        {
            value = null;
            staticShape = true;
            return true;
        }

        if (variableValues.TryGetValue(variable.Name.Value, out value))
        {
            variableName = variable.Name.Value;
            return true;
        }

        value = definition.DefaultValue;
        return value is not null;
    }

    private static double ComputeVariableValue(
        CostSchemaIndex schemaIndex,
        string typeName,
        string variableName,
        IValueNode value,
        ICostVariableValues variableValues,
        ref VariableValueCostCache cache)
    {
        if (value.Kind is not (SyntaxKind.ListValue or SyntaxKind.ObjectValue))
        {
            return ComputeValue(schemaIndex, typeName, value, variableValues, ref cache);
        }

        if (cache.TryGetCost(variableName, typeName, out var cost))
        {
            return cost;
        }

        cost = ComputeValue(schemaIndex, typeName, value, variableValues, ref cache);
        cache.SetCost(variableName, typeName, cost);

        return cost;
    }

    private static double ComputeValue(
        CostSchemaIndex schemaIndex,
        string typeName,
        IValueNode value,
        ICostVariableValues? variableValues,
        ref VariableValueCostCache cache)
    {
        if (value is VariableNode variable)
        {
            if (variableValues is null)
            {
                return schemaIndex.GetInputObjectStaticShape(typeName);
            }

            return variableValues.TryGetValue(variable.Name.Value, out var variableValue)
                && variableValue is not null
                    ? ComputeVariableValue(
                        schemaIndex,
                        typeName,
                        variable.Name.Value,
                        variableValue,
                        variableValues,
                        ref cache)
                    : 0.0;
        }

        if (value is NullValueNode)
        {
            return 0.0;
        }

        if (value is ListValueNode list)
        {
            var cost = 0.0;

            foreach (var item in list.Items)
            {
                cost += ComputeValue(schemaIndex, typeName, item, variableValues, ref cache);
            }

            return cost;
        }

        if (value is ObjectValueNode inputObject
            && schemaIndex.TryGetInputObjectFields(typeName, out var fields))
        {
            var cost = 0.0;

            foreach (var field in fields)
            {
                cost += Compute(
                    schemaIndex,
                    field,
                    FindFieldValue(inputObject, field.Name),
                    variableValues,
                    ref cache);
            }

            return cost;
        }

        return 0.0;
    }

    private static IValueNode? FindFieldValue(ObjectValueNode inputObject, string fieldName)
    {
        foreach (var field in inputObject.Fields)
        {
            if (string.Equals(field.Name.Value, fieldName, StringComparison.Ordinal))
            {
                return field.Value;
            }
        }

        return null;
    }
}
