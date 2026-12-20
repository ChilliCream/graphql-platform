using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using MappingSyntax = HotChocolate.Fusion.Language;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Validates an authored connector schema and reports each violation to the composition log.
/// </summary>
internal static class ConnectorSchemaValidator
{
    private const string ReservedFunctionPrefix = "fusion__";

    /// <summary>
    /// Validates a connector schema and writes every violation to the log.
    /// </summary>
    /// <param name="schema">
    /// The connector schema to validate.
    /// </param>
    /// <param name="allSchemas">
    /// All source schemas of the composition, which are searched for <c>@override</c>
    /// directives that name the connector schema.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the errors.
    /// </param>
    /// <returns>
    /// <c>true</c> when the schema is valid; otherwise, <c>false</c>.
    /// </returns>
    public static bool Validate(
        MutableSchemaDefinition schema,
        IEnumerable<MutableSchemaDefinition> allSchemas,
        ICompositionLog log)
    {
        ArgumentNullException.ThrowIfNull(schema);
        ArgumentNullException.ThrowIfNull(allSchemas);
        ArgumentNullException.ThrowIfNull(log);

        var errorCount = 0;

        void Write(LogEntry entry)
        {
            log.Write(entry);
            errorCount++;
        }

        var sourceNames = ValidateSources(schema, Write);
        ValidateSourceNameConflicts(schema, sourceNames, allSchemas, Write);
        var provided = new HashSet<MutableOutputFieldDefinition>();
        var allMapsParsed = true;

        foreach (var type in schema.Types.OfType<MutableObjectTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                allMapsParsed &= ValidateConnectors(schema, field, sourceNames, provided, Write);
            }
        }

        if (schema.SubscriptionType is not null)
        {
            Write(LogEntryHelper.ConnectorSubscriptionNotSupported(schema));
        }

        ValidateDirectivePlacement(schema, Write);

        var allArgumentMapsParsed = TryGetKeyFields(schema, Write, out var keyFields);

        // Coverage is skipped when a selection, @require or @is map cannot be parsed.
        if (allMapsParsed && allArgumentMapsParsed)
        {
            ValidateCoverage(schema, provided, keyFields, Write);
        }

        ValidateOverrides(schema, allSchemas, Write);

        return errorCount == 0;
    }

    private static HashSet<string> ValidateSources(MutableSchemaDefinition schema, Action<LogEntry> write)
    {
        var sourceNames = new HashSet<string>(StringComparer.Ordinal);
        var duplicateNames = new HashSet<string>(StringComparer.Ordinal);

        foreach (var directive in schema.Directives[HttpSource])
        {
            var name = GetString(directive, ArgumentNames.Name);

            if (name is not null && !sourceNames.Add(name) && duplicateNames.Add(name))
            {
                write(LogEntryHelper.ConnectorSourceDuplicated(name, schema));
            }

            ValidateHeaders(directive, name ?? string.Empty, null, schema, write);
            ValidateHttpMappings(directive, name ?? "schema", null, schema, write);
        }

        return sourceNames;
    }

    /// <summary>
    /// Reports each HTTP source name that is also the name of another source schema or an HTTP
    /// source name of another source schema, because both would be the same entry in the source
    /// schema settings. A source named like its own schema is one entry and stays valid.
    /// </summary>
    private static void ValidateSourceNameConflicts(
        MutableSchemaDefinition schema,
        HashSet<string> sourceNames,
        IEnumerable<MutableSchemaDefinition> allSchemas,
        Action<LogEntry> write)
    {
        if (sourceNames.Count == 0)
        {
            return;
        }

        var orderedNames = sourceNames.Order(StringComparer.Ordinal).ToArray();
        var isBeforeSchema = true;

        foreach (var other in allSchemas)
        {
            if (ReferenceEquals(other, schema))
            {
                isBeforeSchema = false;
                continue;
            }

            foreach (var name in orderedNames)
            {
                if (other.Name == name)
                {
                    write(LogEntryHelper.ConnectorSourceNamesSchema(name, schema, other));
                }
                else if (isBeforeSchema && DeclaresHttpSource(other, name))
                {
                    // Of two schemas that declare the same source, the later one reports it.
                    write(LogEntryHelper.ConnectorSourceDeclaredInOtherSchema(name, schema, other));
                }
            }
        }
    }

    private static bool DeclaresHttpSource(MutableSchemaDefinition schema, string name)
    {
        foreach (var directive in schema.Directives[HttpSource])
        {
            if (GetString(directive, ArgumentNames.Name) == name)
            {
                return true;
            }
        }

        return false;
    }

    private static bool ValidateConnectors(
        MutableSchemaDefinition schema,
        MutableOutputFieldDefinition field,
        HashSet<string> sourceNames,
        HashSet<MutableOutputFieldDefinition> provided,
        Action<LogEntry> write)
    {
        var isParsed = true;

        foreach (var directive in field.Directives)
        {
            if (directive.Name is not (Http or Map))
            {
                continue;
            }

            if (directive.Name == Http)
            {
                ValidateSourceReference(schema, field, directive, sourceNames, write);
                var coordinate = field.Coordinate;
                var location = coordinate.ToString();
                ValidateHeaders(directive, location, coordinate, schema, write);
                ValidateHttpMappings(directive, location, coordinate, schema, write);
            }

            isParsed &= ValidateSelection(schema, field, directive, provided, write);
        }

        return isParsed;
    }

    private static void ValidateSourceReference(
        MutableSchemaDefinition schema,
        MutableOutputFieldDefinition field,
        Directive directive,
        HashSet<string> sourceNames,
        Action<LogEntry> write)
    {
        var source = GetString(directive, ArgumentNames.Source);

        if (source is not null)
        {
            if (!sourceNames.Contains(source))
            {
                write(LogEntryHelper.ConnectorSourceUnknown(directive, field, source, schema));
            }

            return;
        }

        var route = GetString(directive, ArgumentNames.Route);

        if (route is not null && !IsAbsoluteHttpUrl(route))
        {
            write(LogEntryHelper.ConnectorRouteNotAbsolute(directive, field, schema));
        }
    }

    private static bool IsAbsoluteHttpUrl(string route)
        => route.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || route.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static void ValidateHeaders(
        Directive directive,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema,
        Action<LogEntry> write)
    {
        if (!directive.Arguments.TryGetValue(ArgumentNames.Headers, out var headers))
        {
            return;
        }

        var entries = headers switch
        {
            ListValueNode list => list.Items,
            ObjectValueNode => [headers],
            _ => []
        };

        foreach (var entry in entries)
        {
            if (entry is not ObjectValueNode header)
            {
                continue;
            }

            var setCount = 0;
            var headerName = string.Empty;
            string? template = null;

            foreach (var field in header.Fields)
            {
                if (field.Name.Value == ArgumentNames.Name && field.Value is StringValueNode name)
                {
                    headerName = name.Value;
                }
                else if (field.Name.Value is ArgumentNames.Value or ArgumentNames.From
                    && field.Value is not NullValueNode)
                {
                    setCount++;

                    if (field.Name.Value == ArgumentNames.Value
                        && field.Value is StringValueNode value)
                    {
                        template = value.Value;
                    }
                }
            }

            ValidateMapping(
                template,
                true,
                $"@{directive.Name} headers.value",
                headerName,
                location,
                coordinate,
                directive,
                schema,
                write);

            if (setCount != 1)
            {
                write(LogEntryHelper.ConnectorHeaderInvalid(directive, headerName, location, coordinate, schema));
            }
        }
    }

    private static void ValidateHttpMappings(
        Directive directive,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema,
        Action<LogEntry> write)
    {
        foreach (var argument in directive.Arguments)
        {
            switch (argument.Name)
            {
                case ArgumentNames.Route or ArgumentNames.BaseUrl:
                    Validate(argument.Value as StringValueNode, argument.Name, isTemplate: true);
                    break;

                case ArgumentNames.Body or ArgumentNames.PathSegments or ArgumentNames.QueryParams
                    or ArgumentNames.IsSuccess:
                    Validate(argument.Value as StringValueNode, argument.Name);
                    break;

                case ArgumentNames.Errors when argument.Value is ObjectValueNode errors:
                    foreach (var field in errors.Fields)
                    {
                        if (field.Name.Value is ArgumentNames.Message or ArgumentNames.Extensions)
                        {
                            Validate(field.Value as StringValueNode, $"errors.{field.Name.Value}");
                        }
                    }

                    break;
            }
        }

        void Validate(StringValueNode? value, string argumentName, bool isTemplate = false)
            => ValidateMapping(
                value?.Value,
                isTemplate,
                $"@{directive.Name} {argumentName}",
                headerName: null,
                location,
                coordinate,
                directive,
                schema,
                write);
    }

    private static void ValidateMapping(
        string? text,
        bool isTemplate,
        string mapping,
        string? headerName,
        string location,
        SchemaCoordinate? coordinate,
        Directive directive,
        MutableSchemaDefinition schema,
        Action<LogEntry> write)
    {
        if (text is null || !text.Contains(ReservedFunctionPrefix, StringComparison.Ordinal))
        {
            return;
        }

        if (isTemplate)
        {
            MappingSyntax.MappingTemplateNode template;

            try
            {
                template = MappingSyntax.MappingTemplateParser.Parse(text);
            }
            catch (MappingSyntax.FieldSelectionMapSyntaxException)
            {
                return;
            }

            foreach (var expression in template.Parts.OfType<MappingSyntax.TemplateExpressionNode>())
            {
                ValidateFunctionNames(
                    expression.Value,
                    mapping,
                    headerName,
                    location,
                    coordinate,
                    directive,
                    schema,
                    write);
            }
        }
        else if (ConnectorSelectionReader.TryParse(text, out var selection, out _))
        {
            ValidateFunctionNames(
                selection,
                mapping,
                headerName,
                location,
                coordinate,
                directive,
                schema,
                write);
        }
    }

    private static void ValidateFunctionNames(
        MappingSyntax.IFieldSelectionMapSyntaxNode node,
        string mapping,
        string? headerName,
        string location,
        SchemaCoordinate? coordinate,
        Directive directive,
        MutableSchemaDefinition schema,
        Action<LogEntry> write)
    {
        var pending = new Stack<MappingSyntax.IFieldSelectionMapSyntaxNode>();
        pending.Push(node);

        while (pending.TryPop(out var current))
        {
            if (current is MappingSyntax.FunctionCallNode call
                && call.Name.Value.StartsWith(ReservedFunctionPrefix, StringComparison.Ordinal))
            {
                write(LogEntryHelper.ConnectorFunctionNameReserved(
                    directive,
                    call.Name.Value,
                    mapping,
                    headerName,
                    location,
                    coordinate,
                    schema));
            }

            foreach (var child in current.GetNodes())
            {
                pending.Push(child);
            }
        }
    }

    private static bool ValidateSelection(
        MutableSchemaDefinition schema,
        MutableOutputFieldDefinition field,
        Directive directive,
        HashSet<MutableOutputFieldDefinition> provided,
        Action<LogEntry> write)
    {
        if (GetString(directive, ArgumentNames.Selection) is not { Length: > 0 } text)
        {
            return true;
        }

        if (!ConnectorSelectionReader.TryParse(text, out var selection, out _))
        {
            return false;
        }

        ValidateFunctionNames(
            selection,
            $"@{directive.Name} selection",
            headerName: null,
            field.Coordinate.ToString(),
            field.Coordinate,
            directive,
            schema,
            write);

        var fields = ConnectorSelectionReader.ReadProvidedFields(
            schema, selection, field.Type.AsTypeDefinition());

        foreach (var providedField in fields.Select(f => f.Field).Distinct())
        {
            provided.Add(providedField);

            if (providedField.Arguments.Count > 0)
            {
                write(LogEntryHelper.ConnectorSelectionProvidesFieldWithArguments(directive, field, providedField, schema));
            }
        }

        return true;
    }

    private static void ValidateDirectivePlacement(MutableSchemaDefinition schema, Action<LogEntry> write)
    {
        CheckDirectives(schema.Directives, "schema", null, schema, write);

        foreach (var type in schema.Types)
        {
            switch (type)
            {
                case MutableComplexTypeDefinition complexType:
                    CheckDirectives(complexType.Directives, type.Name, type.Coordinate, schema, write);

                    foreach (var field in complexType.Fields)
                    {
                        if (complexType is MutableInterfaceTypeDefinition)
                        {
                            CheckDirectives(
                                field.Directives,
                                field.Coordinate.ToString(),
                                field.Coordinate,
                                schema,
                                write);
                        }

                        foreach (var argument in field.Arguments)
                        {
                            CheckDirectives(
                                argument.Directives,
                                argument.Coordinate.ToString(),
                                argument.Coordinate,
                                schema,
                                write);
                        }
                    }

                    break;

                case MutableInputObjectTypeDefinition inputType:
                    CheckDirectives(inputType.Directives, type.Name, type.Coordinate, schema, write);

                    foreach (var field in inputType.Fields)
                    {
                        CheckDirectives(
                            field.Directives,
                            field.Coordinate.ToString(),
                            field.Coordinate,
                            schema,
                            write);
                    }

                    break;

                case MutableEnumTypeDefinition enumType:
                    CheckDirectives(enumType.Directives, type.Name, type.Coordinate, schema, write);

                    foreach (var value in enumType.Values)
                    {
                        CheckDirectives(
                            value.Directives,
                            value.Coordinate.ToString(),
                            value.Coordinate,
                            schema,
                            write);
                    }

                    break;

                case MutableUnionTypeDefinition unionType:
                    CheckDirectives(unionType.Directives, type.Name, type.Coordinate, schema, write);
                    break;

                case MutableScalarTypeDefinition scalarType:
                    CheckDirectives(scalarType.Directives, type.Name, type.Coordinate, schema, write);
                    break;
            }
        }
    }

    private static void CheckDirectives(
        DirectiveCollection directives,
        string location,
        SchemaCoordinate? coordinate,
        MutableSchemaDefinition schema,
        Action<LogEntry> write)
    {
        foreach (var directive in directives)
        {
            if (directive.Name is Http or Map)
            {
                write(LogEntryHelper.ConnectorDirectiveMisplaced(directive, location, coordinate, schema));
            }
        }
    }

    private static void ValidateCoverage(
        MutableSchemaDefinition schema,
        HashSet<MutableOutputFieldDefinition> provided,
        HashSet<MutableOutputFieldDefinition> keyFields,
        Action<LogEntry> write)
    {
        foreach (var type in schema.Types.OfType<MutableObjectTypeDefinition>())
        {
            if (type == schema.SubscriptionType)
            {
                continue;
            }

            foreach (var field in type.Fields)
            {
                if (!field.Directives.ContainsName(Http)
                    && !field.Directives.ContainsName(Map)
                    && !provided.Contains(field)
                    && !keyFields.Contains(field))
                {
                    write(LogEntryHelper.ConnectorFieldNotProvided(type, field, schema));
                }
            }
        }
    }

    /// <summary>
    /// Gets the fields that a <c>@require</c> map reads on the parent type and that an
    /// <c>@is</c> map reads on the type a field returns. Returns <c>false</c> when a map
    /// cannot be parsed.
    /// </summary>
    private static bool TryGetKeyFields(
        MutableSchemaDefinition schema,
        Action<LogEntry> write,
        out HashSet<MutableOutputFieldDefinition> keyFields)
    {
        keyFields = [];
        var allMapsParsed = true;

        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                foreach (var argument in field.Arguments)
                {
                    if (argument.Directives.FirstOrDefault(Require) is { } require
                        && GetString(require, ArgumentNames.Field) is { } requireMap)
                    {
                        if (ConnectorSelectionReader.TryParse(requireMap, out var requireSelection, out _))
                        {
                            ValidateFunctionNames(
                                requireSelection,
                                "@require field",
                                headerName: null,
                                argument.Coordinate.ToString(),
                                argument.Coordinate,
                                require,
                                schema,
                                write);
                            ConnectorSelectionReader.CollectRequirementFields(
                                schema,
                                requireSelection,
                                type,
                                keyFields);
                        }
                        else
                        {
                            allMapsParsed = false;
                        }
                    }

                    if (argument.Directives.FirstOrDefault(Is) is { } isDirective
                        && GetString(isDirective, ArgumentNames.Field) is { } isMap)
                    {
                        if (ConnectorSelectionReader.TryParse(isMap, out var isSelection, out _))
                        {
                            ValidateFunctionNames(
                                isSelection,
                                "@is field",
                                headerName: null,
                                argument.Coordinate.ToString(),
                                argument.Coordinate,
                                isDirective,
                                schema,
                                write);
                            ConnectorSelectionReader.CollectReadFields(
                                schema,
                                isSelection,
                                field.Type.AsTypeDefinition(),
                                keyFields);
                        }
                        else
                        {
                            allMapsParsed = false;
                        }
                    }
                }
            }
        }

        return allMapsParsed;
    }

    private static void ValidateOverrides(
        MutableSchemaDefinition connectorSchema,
        IEnumerable<MutableSchemaDefinition> allSchemas,
        Action<LogEntry> write)
    {
        foreach (var schema in allSchemas)
        {
            foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
            {
                foreach (var field in type.Fields)
                {
                    foreach (var directive in field.Directives[Override])
                    {
                        if (GetString(directive, ArgumentNames.From) == connectorSchema.Name)
                        {
                            write(LogEntryHelper.ConnectorOverrideFromConnectorSchema(directive, field, schema, connectorSchema.Name));
                        }
                    }
                }
            }
        }
    }

    private static string? GetString(Directive directive, string argumentName)
        => directive.Arguments.TryGetValue(argumentName, out var value) && value is StringValueNode text
            ? text.Value
            : null;
}
