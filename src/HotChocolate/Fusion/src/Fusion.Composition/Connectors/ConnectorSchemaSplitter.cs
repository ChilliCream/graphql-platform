using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Errors;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Fusion.Results;
using HotChocolate.Language;
using HotChocolate.Serialization;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using StringValueNode = HotChocolate.Language.StringValueNode;

namespace HotChocolate.Fusion.Connectors;

/// <summary>
/// Splits each connector schema into one source schema per <c>@http</c> or <c>@map</c>
/// occurrence, so that the later composition stages see ordinary source schemas.
/// </summary>
internal static class ConnectorSchemaSplitter
{
    private const string HttpKind = "Http";
    private const string MapKind = "Map";
    private const string LookupFieldPrefix = "fusion__lookup_";

    private static readonly SchemaFormatterOptions s_formatterOptions = new()
    {
        OrderTypesByName = false,
        OrderFieldsByName = false,
        OrderEnumValuesByName = false
    };

    /// <summary>
    /// Replaces every connector schema in <paramref name="schemas"/> with the source schemas
    /// generated from its connectors. Schemas without connectors are returned unchanged.
    /// </summary>
    /// <param name="schemas">
    /// The preprocessed source schemas.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the errors of the split.
    /// </param>
    /// <returns>
    /// The source schemas that the later composition stages work on.
    /// </returns>
    public static CompositionResult<ImmutableSortedSet<MutableSchemaDefinition>> Split(
        ImmutableSortedSet<MutableSchemaDefinition> schemas,
        ICompositionLog log)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(log);

        var result = ImmutableSortedSet.CreateBuilder(new SchemaByNameComparer<MutableSchemaDefinition>());
        var hasErrors = false;

        foreach (var schema in schemas)
        {
            if (schema.Features.Get<ConnectorKindMetadata>()?.Kind != HttpKind)
            {
                result.Add(schema);
                continue;
            }

            if (!SplitSchema(schema, log, result))
            {
                hasErrors = true;
            }
        }

        if (hasErrors)
        {
            return ErrorHelper.SourceSchemaPreprocessingFailed();
        }

        return result.ToImmutable();
    }

    private static bool SplitSchema(
        MutableSchemaDefinition schema,
        ICompositionLog log,
        ImmutableSortedSet<MutableSchemaDefinition>.Builder result)
    {
        var document = SchemaFormatter.FormatAsDocument(schema, s_formatterOptions);
        var generatedSchemas = new List<MutableSchemaDefinition>();
        var success = true;

        foreach (var occurrence in GetConnectorOccurrences(schema))
        {
            var plan = new SplitPlan(schema);
            plan.KeepField(occurrence.Type, occurrence.Field);

            if (occurrence.Directive.Arguments.TryGetValue(ArgumentNames.Selection, out var selection)
                && selection is StringValueNode { Value: { Length: > 0 } selectionText }
                && TryParseSelectionMap(selectionText, out var selectionMap))
            {
                CollectProvidedFields(selectionMap, occurrence.Field.Type.AsTypeDefinition(), plan);
            }

            string[] keyFieldNames = [];

            if (!IsRootType(schema, occurrence.Type))
            {
                (keyFieldNames, var isRequired) =
                    GetParentKeyFieldNames(schema, occurrence.Type, occurrence.Field);

                if (keyFieldNames.Length == 0)
                {
                    log.Write(
                        LogEntryHelper.ConnectorParentKeyMissing(
                            occurrence.Field,
                            occurrence.Type,
                            schema));
                    success = false;
                    continue;
                }

                foreach (var keyFieldName in keyFieldNames)
                {
                    plan.KeepField(occurrence.Type, occurrence.Type.Fields[keyFieldName]);

                    // A required field must not be served by the requiring schema.
                    if (isRequired)
                    {
                        plan.MarkExternal(occurrence.Type.Name, keyFieldName);
                    }
                }
            }

            var name = $"{schema.Name}_{occurrence.Type.Name}_{occurrence.Field.Name}_{occurrence.Index}";
            var sourceText = CreateDocument(document, plan, occurrence).ToString();
            var parsingResult = new SourceSchemaParser(new SourceSchemaText(name, sourceText), log).Parse();

            if (parsingResult.IsFailure)
            {
                success = false;
                continue;
            }

            var generatedSchema = parsingResult.Value;

            if (keyFieldNames.Length > 0)
            {
                AddParentLookup(generatedSchema, occurrence.Type.Name, keyFieldNames);
            }

            generatedSchema.Features.Set(
                new ConnectorKindMetadata(occurrence.Directive.Name == Http ? HttpKind : MapKind));
            generatedSchema.Features.Set(
                new ConnectorOriginMetadata(
                    schema.Name,
                    occurrence.Type.Name,
                    occurrence.Field.Name,
                    occurrence.Index));

            generatedSchemas.Add(generatedSchema);
        }

        MarkSharedFieldsShareable(generatedSchemas);

        foreach (var generatedSchema in generatedSchemas)
        {
            result.Add(generatedSchema);
        }

        return success;
    }

    private static IEnumerable<ConnectorOccurrence> GetConnectorOccurrences(MutableSchemaDefinition schema)
    {
        foreach (var type in schema.Types.OfType<MutableComplexTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                var index = 0;

                foreach (var directive in field.Directives)
                {
                    if (IsConnectorDirective(directive.Name))
                    {
                        yield return new ConnectorOccurrence(type, field, directive, index++);
                    }
                }
            }
        }
    }

    private static bool IsConnectorDirective(string directiveName)
        => directiveName is Http or Map;

    private static bool IsRootType(MutableSchemaDefinition schema, MutableComplexTypeDefinition type)
        => type is MutableObjectTypeDefinition objectType && schema.IsRootOperationType(objectType);

    private static bool TryParseSelectionMap(
        string text,
        [NotNullWhen(true)] out IValueSelectionNode? selectionMap)
    {
        try
        {
            selectionMap = FieldSelectionMapParser.Parse(text);
            return true;
        }
        catch (FieldSelectionMapSyntaxException)
        {
            selectionMap = null;
            return false;
        }
    }

    /// <summary>
    /// Records the fields that the output shape of a selection map provides on the given type.
    /// </summary>
    private static void CollectProvidedFields(
        IValueSelectionNode selection,
        ITypeDefinition type,
        SplitPlan plan)
    {
        switch (selection)
        {
            case ObjectValueSelectionNode objectSelection:
                foreach (var fieldSelection in objectSelection.Fields)
                {
                    foreach (var declaringType in plan.GetTypesWithFields(type))
                    {
                        if (!declaringType.Fields.TryGetField(fieldSelection.Name.Value, out var field))
                        {
                            continue;
                        }

                        plan.KeepField(declaringType, field);

                        if (fieldSelection.ValueSelection is { } valueSelection)
                        {
                            CollectProvidedFields(valueSelection, field.Type.AsTypeDefinition(), plan);
                        }
                    }
                }

                break;

            case PathObjectValueSelectionNode pathObjectSelection:
                CollectProvidedFields(pathObjectSelection.ObjectValueSelection, type, plan);
                break;

            case PathListValueSelectionNode pathListSelection:
                CollectProvidedFields(pathListSelection.ListValueSelection, type, plan);
                break;

            case ListValueSelectionNode listSelection:
                CollectProvidedFields(listSelection.ElementSelection, type, plan);
                break;

            case ChoiceValueSelectionNode choiceSelection:
                foreach (var branch in choiceSelection.Branches)
                {
                    CollectProvidedFields(branch, type, plan);
                }

                break;
        }
    }

    /// <summary>
    /// Gets the fields of the parent type that key the generated lookup of a connector: the parent
    /// fields named by its <c>@require</c> arguments, or else the fields that the first lookup of
    /// the parent type in the authored schema maps its arguments to.
    /// </summary>
    private static (string[] FieldNames, bool IsRequired) GetParentKeyFieldNames(
        MutableSchemaDefinition schema,
        MutableComplexTypeDefinition parentType,
        MutableOutputFieldDefinition field)
    {
        var keyFieldNames = new List<string>();

        foreach (var argument in field.Arguments)
        {
            if (argument.Directives.FirstOrDefault(Require) is { } require
                && require.Arguments.TryGetValue(ArgumentNames.Field, out var value)
                && value is StringValueNode { Value: { Length: > 0 } text }
                && GetPlainFieldName(text) is { } fieldName
                && IsKeyField(parentType, fieldName)
                && !keyFieldNames.Contains(fieldName))
            {
                keyFieldNames.Add(fieldName);
            }
        }

        if (keyFieldNames.Count > 0)
        {
            return ([.. keyFieldNames], true);
        }

        var lookup = schema.QueryType?.Fields.AsEnumerable().FirstOrDefault(
            f => f.Directives.ContainsName(Lookup)
                && f.Type.AsTypeDefinition().Name == parentType.Name);

        if (lookup is null)
        {
            return ([], false);
        }

        foreach (var argument in lookup.Arguments)
        {
            var fieldName = argument.Name;

            if (argument.Directives.FirstOrDefault(Is) is { } isDirective)
            {
                fieldName =
                    isDirective.Arguments.TryGetValue(ArgumentNames.Field, out var value)
                    && value is StringValueNode { Value: { Length: > 0 } text }
                        ? GetPlainFieldName(text)
                        : null;
            }

            if (fieldName is not null
                && IsKeyField(parentType, fieldName)
                && !keyFieldNames.Contains(fieldName))
            {
                keyFieldNames.Add(fieldName);
            }
        }

        return ([.. keyFieldNames], false);
    }

    private static string? GetPlainFieldName(string fieldSelectionMap)
    {
        if (TryParseSelectionMap(fieldSelectionMap, out var selectionMap)
            && selectionMap is PathNode
            {
                ContextName: null,
                TypeName: null,
                PathSegment: { TypeName: null, PathSegment: null, Arguments.Length: 0 } segment
            })
        {
            return segment.FieldName.Value;
        }

        return null;
    }

    private static bool IsKeyField(MutableComplexTypeDefinition type, string fieldName)
        => type.Fields.TryGetField(fieldName, out var field)
            && field.Arguments.Count == 0
            && field.Type.AsTypeDefinition() is MutableScalarTypeDefinition or MutableEnumTypeDefinition;

    private static DocumentNode CreateDocument(
        DocumentNode document,
        SplitPlan plan,
        ConnectorOccurrence occurrence)
    {
        plan.CompleteTypes();

        var definitions = new List<IDefinitionNode>();

        foreach (var definition in document.Definitions)
        {
            switch (definition)
            {
                case SchemaDefinitionNode schemaDefinition:
                    var operationTypes = schemaDefinition.OperationTypes
                        .Where(t => plan.IsTypeKept(t.Type.Name.Value))
                        .ToArray();

                    if (operationTypes.Length > 0)
                    {
                        definitions.Add(schemaDefinition.WithOperationTypes(operationTypes));
                    }
                    else if (schemaDefinition.Directives.Count > 0)
                    {
                        definitions.Add(
                            new SchemaExtensionNode(null, schemaDefinition.Directives, []));
                    }

                    break;

                case ObjectTypeDefinitionNode objectType when plan.IsTypeKept(objectType.Name.Value):
                    definitions.Add(
                        objectType
                            .WithFields(FilterFields(objectType.Name.Value, objectType.Fields, plan, occurrence))
                            .WithInterfaces(FilterNamedTypes(objectType.Interfaces, plan)));
                    break;

                case InterfaceTypeDefinitionNode interfaceType when plan.IsTypeKept(interfaceType.Name.Value):
                    definitions.Add(
                        interfaceType
                            .WithFields(FilterFields(interfaceType.Name.Value, interfaceType.Fields, plan, occurrence))
                            .WithInterfaces(FilterNamedTypes(interfaceType.Interfaces, plan)));
                    break;

                case UnionTypeDefinitionNode unionType when plan.IsTypeKept(unionType.Name.Value):
                    definitions.Add(unionType.WithTypes(FilterNamedTypes(unionType.Types, plan)));
                    break;

                case INamedSyntaxNode namedType
                    and (InputObjectTypeDefinitionNode or EnumTypeDefinitionNode or ScalarTypeDefinitionNode)
                    when plan.IsTypeKept(namedType.Name.Value):
                    definitions.Add(definition);
                    break;

                case DirectiveDefinitionNode directiveDefinition
                    when !FusionBuiltIns.SourceSchemaDirectives.ContainsKey(directiveDefinition.Name.Value):
                    definitions.Add(definition);
                    break;
            }
        }

        return new DocumentNode(definitions);
    }

    private static List<FieldDefinitionNode> FilterFields(
        string typeName,
        IReadOnlyList<FieldDefinitionNode> fields,
        SplitPlan plan,
        ConnectorOccurrence occurrence)
    {
        var keptFields = new List<FieldDefinitionNode>();

        foreach (var field in fields)
        {
            if (!plan.IsFieldKept(typeName, field.Name.Value))
            {
                continue;
            }

            var isConnectedField =
                typeName == occurrence.Type.Name
                && field.Name.Value == occurrence.Field.Name;
            var directives = new List<DirectiveNode>();
            var index = 0;

            foreach (var directive in field.Directives)
            {
                if (!IsConnectorDirective(directive.Name.Value))
                {
                    directives.Add(directive);
                    continue;
                }

                if (isConnectedField && index == occurrence.Index)
                {
                    directives.Add(directive);
                }

                index++;
            }

            if (plan.IsFieldExternal(typeName, field.Name.Value)
                && !directives.Exists(d => d.Name.Value == External))
            {
                directives.Add(new DirectiveNode(External));
            }

            keptFields.Add(field.WithDirectives(directives));
        }

        return keptFields;
    }

    private static List<NamedTypeNode> FilterNamedTypes(
        IReadOnlyList<NamedTypeNode> types,
        SplitPlan plan)
        => [.. types.Where(t => plan.IsTypeKept(t.Name.Value))];

    private static void AddParentLookup(
        MutableSchemaDefinition schema,
        string parentTypeName,
        string[] keyFieldNames)
    {
        var parentType = (MutableComplexTypeDefinition)schema.Types[parentTypeName];
        var queryType = schema.QueryType;

        if (queryType is null)
        {
            queryType = new MutableObjectTypeDefinition(WellKnownTypeNames.Query);
            schema.Types.Add(queryType);
            schema.QueryType = queryType;
        }

        var lookupName =
            LookupFieldPrefix
            + char.ToLowerInvariant(parentTypeName[0]) + parentTypeName[1..]
            + "By"
            + string.Join("And", keyFieldNames.Select(n => char.ToUpperInvariant(n[0]) + n[1..]));
        var lookup = new MutableOutputFieldDefinition(lookupName, parentType);
        var isDefinition = schema.DirectiveDefinitions[Is];

        foreach (var keyFieldName in keyFieldNames)
        {
            var argument = new MutableInputFieldDefinition(
                keyFieldName,
                (IInputType)parentType.Fields[keyFieldName].Type);
            argument.Directives.Add(
                new Directive(isDefinition, new ArgumentAssignment(ArgumentNames.Field, keyFieldName)));
            lookup.Arguments.Add(argument);
        }

        lookup.Directives.Add(new Directive(schema.DirectiveDefinitions[WellKnownDirectiveNames.Internal]));
        lookup.Directives.Add(new Directive(schema.DirectiveDefinitions[Lookup]));
        queryType.Fields.Add(lookup);
    }

    /// <summary>
    /// Marks the object fields that more than one schema generated from the same connector
    /// schema provides as <c>@shareable</c>.
    /// </summary>
    private static void MarkSharedFieldsShareable(List<MutableSchemaDefinition> generatedSchemas)
    {
        var fieldsByCoordinate = new Dictionary<(string, string), List<MutableOutputFieldDefinition>>();

        foreach (var schema in generatedSchemas)
        {
            foreach (var type in schema.Types.OfType<MutableObjectTypeDefinition>())
            {
                if (type.Directives.ContainsName(WellKnownDirectiveNames.Internal))
                {
                    continue;
                }

                foreach (var field in type.Fields)
                {
                    if (field.Directives.ContainsName(WellKnownDirectiveNames.Internal)
                        || field.Directives.ContainsName(External))
                    {
                        continue;
                    }

                    if (!fieldsByCoordinate.TryGetValue((type.Name, field.Name), out var fields))
                    {
                        fields = [];
                        fieldsByCoordinate.Add((type.Name, field.Name), fields);
                    }

                    fields.Add(field);
                }
            }
        }

        foreach (var fields in fieldsByCoordinate.Values)
        {
            if (fields.Count < 2)
            {
                continue;
            }

            foreach (var field in fields)
            {
                if (!field.Directives.ContainsName(Shareable))
                {
                    field.Directives.Add(
                        new Directive(FusionBuiltIns.SourceSchemaDirectives[Shareable]));
                }
            }
        }
    }

    private sealed record ConnectorOccurrence(
        MutableComplexTypeDefinition Type,
        MutableOutputFieldDefinition Field,
        Directive Directive,
        int Index);

    /// <summary>
    /// The types and fields of the authored schema that one generated schema keeps.
    /// </summary>
    private sealed class SplitPlan(MutableSchemaDefinition schema)
    {
        private readonly Dictionary<string, HashSet<string>> _fields = new(StringComparer.Ordinal);
        private readonly HashSet<string> _types = new(StringComparer.Ordinal);
        private readonly HashSet<(string, string)> _externalFields = [];

        public void KeepField(MutableComplexTypeDefinition type, MutableOutputFieldDefinition field)
        {
            if (!_fields.TryGetValue(type.Name, out var fieldNames))
            {
                fieldNames = new HashSet<string>(StringComparer.Ordinal);
                _fields.Add(type.Name, fieldNames);
            }

            fieldNames.Add(field.Name);
        }

        public bool IsFieldKept(string typeName, string fieldName)
            => _fields.TryGetValue(typeName, out var fieldNames) && fieldNames.Contains(fieldName);

        public bool IsTypeKept(string typeName) => _types.Contains(typeName);

        public void MarkExternal(string typeName, string fieldName)
            => _externalFields.Add((typeName, fieldName));

        public bool IsFieldExternal(string typeName, string fieldName)
            => _externalFields.Contains((typeName, fieldName));

        /// <summary>
        /// Gets the type and, for an abstract type, its possible types, which an object
        /// selection on the type provides fields for.
        /// </summary>
        public IEnumerable<MutableComplexTypeDefinition> GetTypesWithFields(ITypeDefinition type)
        {
            switch (type)
            {
                case MutableObjectTypeDefinition objectType:
                    yield return objectType;
                    break;

                case MutableInterfaceTypeDefinition interfaceType:
                    yield return interfaceType;

                    foreach (var implementingType in schema.Types.OfType<MutableComplexTypeDefinition>())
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
        /// Keeps every type that a kept field, argument, input field or user directive definition
        /// refers to.
        /// </summary>
        public void CompleteTypes()
        {
            var queue = new Queue<ITypeDefinition>();

            foreach (var typeName in _fields.Keys)
            {
                Enqueue(schema.Types[typeName]);
            }

            foreach (var directiveDefinition in schema.DirectiveDefinitions)
            {
                if (FusionBuiltIns.SourceSchemaDirectives.ContainsKey(directiveDefinition.Name))
                {
                    continue;
                }

                foreach (var argument in directiveDefinition.Arguments)
                {
                    Enqueue(argument.Type.AsTypeDefinition());
                }
            }

            while (queue.TryDequeue(out var type))
            {
                switch (type)
                {
                    case MutableComplexTypeDefinition complexType:
                        foreach (var field in complexType.Fields)
                        {
                            if (!IsFieldKept(complexType.Name, field.Name))
                            {
                                continue;
                            }

                            Enqueue(field.Type.AsTypeDefinition());

                            foreach (var argument in field.Arguments)
                            {
                                Enqueue(argument.Type.AsTypeDefinition());
                            }
                        }

                        break;

                    case MutableUnionTypeDefinition unionType:
                        foreach (var memberType in unionType.Types)
                        {
                            Enqueue(memberType);
                        }

                        break;

                    case MutableInputObjectTypeDefinition inputType:
                        foreach (var field in inputType.Fields)
                        {
                            Enqueue(field.Type.AsTypeDefinition());
                        }

                        break;
                }
            }

            void Enqueue(ITypeDefinition type)
            {
                if (!FusionBuiltIns.IsBuiltInConnectorType(type) && _types.Add(type.Name))
                {
                    queue.Enqueue(type);
                }
            }
        }
    }
}
