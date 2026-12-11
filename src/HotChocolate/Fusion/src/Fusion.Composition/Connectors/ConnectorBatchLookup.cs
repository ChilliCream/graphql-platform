using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using IntValueNode = HotChocolate.Language.IntValueNode;
using StringValueNode = HotChocolate.Language.StringValueNode;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Validates <c>@batch</c> lookups of connector schemas and presents them to the planner as
/// ordinary single-entity lookups.
/// </summary>
internal static class ConnectorBatchLookup
{
    /// <summary>
    /// Reports every <c>@batch</c> in a schema that is not a connector schema.
    /// </summary>
    /// <param name="schema">
    /// The source schema to inspect.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the errors.
    /// </param>
    /// <returns>
    /// <c>true</c> when the schema does not apply <c>@batch</c>; otherwise, <c>false</c>.
    /// </returns>
    public static bool ValidateNotUsed(MutableSchemaDefinition schema, ICompositionLog log)
    {
        var isValid = true;

        foreach (var (type, field) in GetBatchFields(schema))
        {
            log.Write(LogEntryHelper.BatchNotInConnectorSchema(field, type, schema));
            isValid = false;
        }

        return isValid;
    }

    /// <summary>
    /// Reports every <c>@batch</c> field of a connector schema whose shape cannot be rewritten.
    /// </summary>
    /// <param name="schema">
    /// The authored connector schema.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the errors.
    /// </param>
    /// <returns>
    /// The <c>@batch</c> fields that are invalid.
    /// </returns>
    public static HashSet<MutableOutputFieldDefinition> Validate(
        MutableSchemaDefinition schema,
        ICompositionLog log)
    {
        var invalidFields = new HashSet<MutableOutputFieldDefinition>();

        foreach (var (type, field) in GetBatchFields(schema))
        {
            if (GetShapeError(type, field, schema) is { } entry)
            {
                log.Write(entry);
                invalidFields.Add(field);
            }
        }

        return invalidFields;
    }

    /// <summary>
    /// Rewrites the <c>@batch</c> lookup in a generated schema into an internal single-entity
    /// lookup and removes <c>@batch</c> from the schema.
    /// </summary>
    /// <param name="schema">
    /// The generated source schema.
    /// </param>
    /// <param name="typeName">
    /// The name of the type that declares the <c>@batch</c> field.
    /// </param>
    /// <param name="fieldName">
    /// The name of the <c>@batch</c> field.
    /// </param>
    /// <returns>
    /// The batch facts of the rewritten lookup.
    /// </returns>
    public static ConnectorBatchMetadata Rewrite(
        MutableSchemaDefinition schema,
        string typeName,
        string fieldName)
    {
        var type = (MutableComplexTypeDefinition)schema.Types[typeName];
        var field = type.Fields[fieldName];
        var batchDirective = field.Directives[Batch].First();
        var argument = field.Arguments.AsEnumerable().Single(a => a.Type.NullableType() is ListType);
        var keyType = ((ListType)argument.Type.NullableType()).ElementType.NullableType();
        var resultType = ((ListType)field.Type.NullableType()).ElementType.NullableType();
        var isDirective = argument.Directives.FirstOrDefault(Is);
        var keyFieldSelection =
            isDirective is not null
            && isDirective.Arguments.TryGetValue(ArgumentNames.Field, out var value)
            && value is StringValueNode { Value: { Length: > 0 } isMap }
                ? isMap
                : argument.Name;
        var maxSize =
            batchDirective.Arguments.TryGetValue(ArgumentNames.MaxSize, out var maxSizeValue)
            && maxSizeValue is IntValueNode maxSizeNode
                ? maxSizeNode.ToInt32()
                : (int?)null;

        var lookup = new MutableOutputFieldDefinition(
            ConnectorSchemaSplitter.LookupFieldPrefix + field.Name,
            (IOutputType)resultType);
        var lookupArgument = new MutableInputFieldDefinition(
            ConnectorSchemaSplitter.GetPlainFieldName(keyFieldSelection) ?? argument.Name,
            new NonNullType(keyType));

        if (isDirective is not null)
        {
            lookupArgument.Directives.Add(
                new Directive(
                    schema.DirectiveDefinitions[Is],
                    new ArgumentAssignment(ArgumentNames.Field, keyFieldSelection)));
        }

        lookup.Arguments.Add(lookupArgument);
        lookup.Directives.Add(new Directive(schema.DirectiveDefinitions[WellKnownDirectiveNames.Internal]));
        lookup.Directives.Add(new Directive(schema.DirectiveDefinitions[Lookup]));

        if (field.Directives.ContainsName(WellKnownDirectiveNames.Internal))
        {
            // The authored field is removed, so its requests move onto the generated lookup.
            foreach (var httpDirective in field.Directives[Http])
            {
                lookup.Directives.Add(new Directive(httpDirective.Definition, httpDirective.Arguments));
            }

            type.Fields.Remove(field);
        }
        else
        {
            field.Directives.Remove(field.Directives[Lookup].First());

            foreach (var authoredArgument in field.Arguments)
            {
                if (authoredArgument.Directives.FirstOrDefault(Is) is { } authoredIs)
                {
                    authoredArgument.Directives.Remove(authoredIs);
                }
            }
        }

        type.Fields.Add(lookup);
        ApplyKeys(schema, lookup);
        RemoveBatchDirectives(schema);

        return new ConnectorBatchMetadata(argument.Name, maxSize, keyFieldSelection);
    }

    private static void ApplyKeys(MutableSchemaDefinition schema, MutableOutputFieldDefinition lookup)
    {
        var resultType = lookup.Type.AsTypeDefinition();
        var possibleTypes = schema.GetPossibleTypes(resultType).ToArray();

        try
        {
            foreach (var valueSelectionGroup in lookup.GetValueSelectionGroups())
            {
                var keyFields = lookup.GetKeyFields(valueSelectionGroup, schema);

                if (keyFields.Length == 0)
                {
                    continue;
                }

                foreach (var possibleType in possibleTypes)
                {
                    possibleType.ApplyKeyDirective(keyFields);
                }

                if (resultType is MutableInterfaceTypeDefinition interfaceType)
                {
                    interfaceType.ApplyKeyDirective(keyFields);
                }
            }
        }
        catch (FieldSelectionMapSyntaxException)
        {
            // The rules that validate the generated lookup report the invalid map.
        }
    }

    private static void RemoveBatchDirectives(MutableSchemaDefinition schema)
    {
        foreach (var (_, field) in GetBatchFields(schema))
        {
            field.Directives.Remove(field.Directives[Batch].First());
        }
    }

    private static LogEntry? GetShapeError(
        MutableComplexTypeDefinition type,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema)
    {
        if (!field.Directives.ContainsName(Lookup))
        {
            return LogEntryHelper.BatchLookupMissing(field, type, schema);
        }

        if (field.Arguments.AsEnumerable().Count(a => a.Type.NullableType() is ListType) != 1)
        {
            return LogEntryHelper.BatchArgumentNotList(field, type, schema);
        }

        if (field.Type.NullableType() is not ListType)
        {
            return LogEntryHelper.BatchResultNotList(field, type, schema);
        }

        if (field.Directives[Batch].First().Arguments.TryGetValue(ArgumentNames.MaxSize, out var value)
            && value is IntValueNode maxSize
            && maxSize.ToInt32() <= 0)
        {
            return LogEntryHelper.BatchMaxSizeInvalid(field, type, schema);
        }

        if (field.Arguments.Count != 1)
        {
            return LogEntryHelper.ConnectorBatchArgumentsInvalid(field, type, schema);
        }

        var argument = field.Arguments.AsEnumerable().Single();

        if (!argument.Directives.ContainsName(Is) && !ReturnsTypeWithField(field, argument.Name))
        {
            return LogEntryHelper.ConnectorBatchKeyMissing(argument, field, type, schema);
        }

        return null;
    }

    private static bool ReturnsTypeWithField(MutableOutputFieldDefinition field, string fieldName)
    {
        var elementType = ((ListType)field.Type.NullableType()).ElementType.AsTypeDefinition();

        return elementType is IComplexTypeDefinition complexType
            && complexType.Fields.ContainsName(fieldName);
    }

    private static List<(MutableComplexTypeDefinition Type, MutableOutputFieldDefinition Field)>
        GetBatchFields(MutableSchemaDefinition schema)
    {
        var fields = new List<(MutableComplexTypeDefinition, MutableOutputFieldDefinition)>();

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                if (field.Directives.ContainsName(Batch))
                {
                    fields.Add((type, field));
                }
            }
        }

        return fields;
    }
}
