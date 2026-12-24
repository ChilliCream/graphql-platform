using System.Buffers.Text;
using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using HotChocolate.Features;
using HotChocolate.Fusion.ApolloConnect;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Errors;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Features;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Fusion.Results;
using HotChocolate.Fusion.SchemaVisitors;
using HotChocolate.Fusion.SyntaxWalkers;
using HotChocolate.Language;
using HotChocolate.Serialization;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.WellKnownDirectiveNames;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using IntValueNode = HotChocolate.Language.IntValueNode;
using LanguageArgumentNode = HotChocolate.Language.ArgumentNode;
using NullValueNode = HotChocolate.Language.NullValueNode;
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
        var schemaNames = new Dictionary<string, string>(StringComparer.Ordinal);
        var generatedSchemas = new List<MutableSchemaDefinition>();
        var hasErrors = false;

        foreach (var schema in schemas)
        {
            if (schema.Features.Get<ConnectorKindMetadata>()?.Kind != HttpKind)
            {
                if (!ValidateBatchNotUsed(schema, log))
                {
                    hasErrors = true;
                }

                result.Add(schema);
                schemaNames[StringUtilities.ToConstantCase(schema.Name)] = schema.Name;
                continue;
            }

            if (!SplitSchema(schema, log, generatedSchemas))
            {
                hasErrors = true;
            }
        }

        foreach (var generatedSchema in generatedSchemas)
        {
            if (!schemaNames.TryAdd(StringUtilities.ToConstantCase(generatedSchema.Name), generatedSchema.Name))
            {
                var origin = generatedSchema.Features.GetRequired<ConnectorOriginMetadata>();

                log.Write(
                    LogEntryHelper.ConnectorSchemaNameConflict(
                        generatedSchema.Name,
                        origin,
                        schemaNames[StringUtilities.ToConstantCase(generatedSchema.Name)]));
                hasErrors = true;
                continue;
            }

            result.Add(generatedSchema);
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
        List<MutableSchemaDefinition> result)
    {
        var document = SchemaFormatter.FormatAsDocument(schema, s_formatterOptions);
        var occurrences = GetConnectorOccurrences(schema)
            .Select(o => (Occurrence: o, ProvidedFields: CollectProvidedFields(schema, o)))
            .ToArray();
        var groupingFields = GetGroupingFields(occurrences);
        var groupingTypes = GetGroupingTypes(schema, groupingFields);
        var invalidBatchFields = ValidateBatchLookups(schema, log, out var batchMaxSizes);
        var generatedSchemas = new List<MutableSchemaDefinition>();
        var success = invalidBatchFields.Count == 0;
        var plans = new List<(SplitPlan Plan, ProvidedSelectionSet Selections, string[] KeyFieldNames,
            ImmutableArray<ConnectorRequirement> Requirements)>();

        foreach (var (occurrence, providedFields) in occurrences)
        {
            if (groupingFields.Contains(occurrence.Field)
                || invalidBatchFields.Contains(occurrence.Field))
            {
                continue;
            }

            var plan = new SplitPlan(schema, occurrence);
            var providedSelections = new ProvidedSelectionSet();

            plan.KeepField(occurrence.Type, occurrence.Field);
            AddProvidedFields(providedFields, plan, providedSelections);

            string[] keyFieldNames = [];
            ImmutableArray<ConnectorRequirement> requirements = [];

            if (groupingTypes.ContainsKey(occurrence.Type.Name))
            {
                KeepGroupingPath(occurrence.Type, groupingTypes, plan);
            }
            else if (!IsRootType(schema, occurrence.Type))
            {
                (keyFieldNames, requirements) = PlanParentType(schema, occurrence, plan);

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

                PlanProvidedParentFields(providedSelections, keyFieldNames, plan);
            }

            plan.CompleteTypes();

            // A selection that provides no field of the composite type it returns leaves
            // nothing to compose, so the connector gets no schema.
            if (!plan.IsFieldKept(occurrence.Type.Name, occurrence.Field.Name))
            {
                continue;
            }

            plans.Add((plan, providedSelections, keyFieldNames, requirements));
        }

        var batchLookups = new List<(string TypeName, HashSet<string> Keys, ProvidedSelectionSet Selections)>();

        var batchSchemas = new Dictionary<SplitPlan, MutableSchemaDefinition?>();

        foreach (var (plan, selections, keyFieldNames, requirements) in plans)
        {
            var occurrence = plan.Occurrence;

            if (occurrence.Directive.Name == Http
                && occurrence.Field.Directives.ContainsName(Batch)
                && GetLookupKeys(schema, occurrence.Field, plan) is { } keys)
            {
                var generatedSchema = GenerateSchema(plan, keyFieldNames, requirements);
                batchSchemas.Add(plan, generatedSchema);

                if (generatedSchema is not null && IsBatchLookupReachable(generatedSchema, occurrence))
                {
                    batchLookups.Add((occurrence.Field.Type.AsTypeDefinition().Name, keys, selections));
                }
            }
        }

        foreach (var (plan, selections, keyFieldNames, requirements) in plans)
        {
            var occurrence = plan.Occurrence;
            var field = occurrence.Field;

            if (batchLookups.Count > 0
                && occurrence.Directive.Name == Http
                && field.Directives.ContainsName(Lookup)
                && !field.Directives.ContainsName(Batch)
                && !field.Type.IsListType()
                && GetLookupKeys(schema, field, plan) is { } keys
                && batchLookups.Exists(b => b.TypeName == field.Type.AsTypeDefinition().Name
                    && b.Keys.SetEquals(keys)
                    && b.Selections.Covers(selections)))
            {
                if (field.Directives.ContainsName(WellKnownDirectiveNames.Internal))
                {
                    continue;
                }

                plan.RemoveLookup = true;
            }

            if (!batchSchemas.TryGetValue(plan, out var generatedSchema))
            {
                generatedSchema = GenerateSchema(plan, keyFieldNames, requirements);
            }

            if (generatedSchema is not null)
            {
                generatedSchemas.Add(generatedSchema);
            }
        }

        MarkSharedFieldsShareable(generatedSchemas);
        result.AddRange(generatedSchemas);

        return success;

        MutableSchemaDefinition? GenerateSchema(
            SplitPlan plan,
            string[] keyFieldNames,
            ImmutableArray<ConnectorRequirement> requirements)
        {
            var occurrence = plan.Occurrence;
            var name = $"{schema.Name}_{occurrence.Type.Name}_{occurrence.Field.Name}_{occurrence.Index}";
            var sourceText = CreateDocument(schema, document, plan).ToString();
            var parsingResult = new SourceSchemaParser(new SourceSchemaText(name, sourceText), log).Parse();

            if (parsingResult.IsFailure)
            {
                success = false;
                return null;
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
                    occurrence.Index,
                    schema.Features.Get<TranslatedConnectDirectives>()
                        ?.GetLabel(occurrence.Directive)));
            generatedSchema.Features.Set(new ConnectorRequirementMetadata(requirements));

            if (batchMaxSizes.TryGetValue(occurrence.Field, out var maxSize))
            {
                generatedSchema.Features.Set(
                    RewriteBatchLookup(
                        generatedSchema,
                        occurrence.Type.Name,
                        occurrence.Field.Name,
                        maxSize));
            }

            return generatedSchema;
        }
    }

    private static bool IsBatchLookupReachable(MutableSchemaDefinition schema, ConnectorOccurrence occurrence)
    {
        if (schema.QueryType is null)
        {
            return false;
        }

        // The generated schema has not been enriched yet. Lookup discovery needs only the lookup flag.
        foreach (var type in schema.Types.OfType<MutableObjectTypeDefinition>())
        {
            foreach (var field in type.Fields)
            {
                field.Features.GetOrSet<SourceOutputFieldMetadata>().IsLookup = field.Directives.ContainsName(Lookup);
            }
        }

        var declaringType = (MutableComplexTypeDefinition)schema.Types[occurrence.Type.Name];
        var lookup = declaringType.Fields[LookupFieldPrefix + occurrence.Field.Name];
        var lookups = new DiscoverLookupsSchemaVisitor(schema).Discover();

        return lookups.TryGetValue(lookup.Type.AsTypeDefinition().Name, out var candidates)
            && candidates.Exists(candidate => ReferenceEquals(candidate.LookupField, lookup));
    }

    private static HashSet<string>? GetLookupKeys(
        MutableSchemaDefinition schema,
        MutableOutputFieldDefinition field,
        SplitPlan plan)
    {
        foreach (var argument in field.Arguments)
        {
            if (argument.Directives.FirstOrDefault(Is) is { } mapping
                && (!mapping.Arguments.TryGetValue(ArgumentNames.Field, out var value)
                    || value is not StringValueNode { Value.Length: > 0 }))
            {
                return null;
            }
        }

        try
        {
            var keys = new HashSet<string>(StringComparer.Ordinal);
            var typeName = field.Type.AsTypeDefinition().Name;

            foreach (var group in field.GetValueSelectionGroups())
            {
                var key = field.GetKeyFields(group, schema);

                if (key.Length == 0 || !IsKeyKept(schema, typeName, key, plan))
                {
                    return null;
                }

                var selection = Utf8GraphQLParser.Syntax.ParseSelectionSet($"{{ {key} }}");
                keys.Add(NormalizeKey(selection));
            }

            return keys.Count == 0 ? null : keys;
        }
        catch (FieldSelectionMapSyntaxException)
        {
            return null;
        }

        static string NormalizeKey(SelectionSetNode selectionSet)
            => string.Join(' ', selectionSet.Selections.Select(FormatSelection).Order(StringComparer.Ordinal));

        static string FormatSelection(ISelectionNode selection)
            => selection switch
            {
                FieldNode { SelectionSet: { } nested } fieldNode =>
                    $"{fieldNode.WithSelectionSet(null).ToString(indented: false)} {{ {NormalizeKey(nested)} }}",
                InlineFragmentNode fragment =>
                    $"... on {fragment.TypeCondition?.Name.Value} {{ {NormalizeKey(fragment.SelectionSet)} }}",
                _ => selection.ToString(indented: false)
            };
    }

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
    private static bool ValidateBatchNotUsed(MutableSchemaDefinition schema, ICompositionLog log)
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
    /// Validates the authored <c>@batch</c> fields of a connector schema before rewriting them.
    /// </summary>
    /// <param name="schema">
    /// The authored connector schema.
    /// </param>
    /// <param name="log">
    /// The composition log that receives the errors.
    /// </param>
    /// <param name="maxSizes">
    /// The validated size limit for each valid <c>@batch</c> field, or <c>null</c> for no limit.
    /// </param>
    /// <returns>
    /// The <c>@batch</c> fields that are invalid.
    /// </returns>
    private static HashSet<MutableOutputFieldDefinition> ValidateBatchLookups(
        MutableSchemaDefinition schema,
        ICompositionLog log,
        out Dictionary<MutableOutputFieldDefinition, int?> maxSizes)
    {
        var invalidFields = new HashSet<MutableOutputFieldDefinition>();
        maxSizes = [];

        foreach (var (type, field) in GetBatchFields(schema))
        {
            if (GetBatchShapeError(type, field, schema, out var maxSize) is { } entry)
            {
                log.Write(entry);
                invalidFields.Add(field);
            }
            else
            {
                maxSizes.Add(field, maxSize);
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
    /// <param name="maxSize">
    /// The validated size limit, or <c>null</c> for no limit.
    /// </param>
    /// <returns>
    /// The batch facts of the rewritten lookup.
    /// </returns>
    private static ConnectorBatchMetadata RewriteBatchLookup(
        MutableSchemaDefinition schema,
        string typeName,
        string fieldName,
        int? maxSize)
    {
        var type = (MutableComplexTypeDefinition)schema.Types[typeName];
        var field = type.Fields[fieldName];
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

        var lookup = new MutableOutputFieldDefinition(
            LookupFieldPrefix + field.Name,
            (IOutputType)resultType);
        var lookupArgument = new MutableInputFieldDefinition(
            GetPlainFieldName(keyFieldSelection) ?? argument.Name,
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
        ApplyBatchLookupKeys(schema, lookup);
        RemoveBatchDirectives(schema);

        return new ConnectorBatchMetadata(argument.Name, maxSize, keyFieldSelection);
    }

    private static void ApplyBatchLookupKeys(MutableSchemaDefinition schema, MutableOutputFieldDefinition lookup)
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

    private static LogEntry? GetBatchShapeError(
        MutableComplexTypeDefinition type,
        MutableOutputFieldDefinition field,
        MutableSchemaDefinition schema,
        out int? maxSize)
    {
        maxSize = null;

        if (!field.Directives.ContainsName(Lookup))
        {
            return LogEntryHelper.BatchLookupMissing(field, type, schema);
        }

        if (field.Arguments.AsEnumerable().Count(a => a.Type.NullableType() is ListType) != 1)
        {
            return LogEntryHelper.BatchArgumentNotList(field, type, schema);
        }

        if (field.Type.NullableType() is not ListType resultType)
        {
            return LogEntryHelper.BatchResultNotList(field, type, schema);
        }

        if (field.Directives[Batch].First().Arguments.TryGetValue(ArgumentNames.MaxSize, out var value)
            && value is not NullValueNode)
        {
            if (value is not IntValueNode number)
            {
                return LogEntryHelper.BatchMaxSizeInvalid(field, type, schema, isNonPositive: false);
            }

            var literal = number.AsSpan();

            if (!Utf8Parser.TryParse(literal, out int size, out var consumed) || consumed != literal.Length)
            {
                return LogEntryHelper.BatchMaxSizeInvalid(field, type, schema, isNonPositive: false);
            }

            if (size <= 0)
            {
                return LogEntryHelper.BatchMaxSizeInvalid(field, type, schema, isNonPositive: true);
            }

            maxSize = size;
        }

        if (field.Arguments.Count != 1)
        {
            return LogEntryHelper.ConnectorBatchArgumentsInvalid(field, type, schema);
        }

        var argument = field.Arguments.AsEnumerable().Single();

        if (!argument.Directives.ContainsName(Is)
            && (resultType.ElementType.AsTypeDefinition() is not IComplexTypeDefinition elementType
                || !elementType.Fields.ContainsName(argument.Name)))
        {
            return LogEntryHelper.ConnectorBatchKeyMissing(argument, field, type, schema);
        }

        return null;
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

    /// <summary>
    /// Gets the fields that the selection of a connector provides on the type its field
    /// returns.
    /// </summary>
    private static ImmutableArray<ConnectorProvidedField> CollectProvidedFields(
        MutableSchemaDefinition schema,
        ConnectorOccurrence occurrence)
        => occurrence.Directive.Arguments.TryGetValue(ArgumentNames.Selection, out var selection)
            && selection is StringValueNode { Value: { Length: > 0 } selectionText }
            && TryParse(selectionText, out var selectionMap)
                ? ProvidedFieldsSyntaxWalker.Instance.Collect(
                    schema,
                    selectionMap,
                    occurrence.Field.Type.AsTypeDefinition())
                : [];

    /// <summary>
    /// Gets the <c>@map</c> fields that group other fields: fields without arguments that
    /// return a single object and whose selection provides none of its fields.
    /// </summary>
    private static HashSet<MutableOutputFieldDefinition> GetGroupingFields(
        (ConnectorOccurrence Occurrence, ImmutableArray<ConnectorProvidedField> ProvidedFields)[]
            occurrences)
    {
        var groupingFields = new HashSet<MutableOutputFieldDefinition>();

        foreach (var (occurrence, providedFields) in occurrences)
        {
            if (occurrence.Directive.Name == Map
                && providedFields.IsEmpty
                && occurrence.Field.Arguments.Count == 0
                && occurrence.Field.Type.NullableType() is MutableObjectTypeDefinition)
            {
                groupingFields.Add(occurrence.Field);
            }
        }

        return groupingFields;
    }

    /// <summary>
    /// Gets the object types that are reachable from a root type only through grouping fields,
    /// with the grouping fields that return them.
    /// </summary>
    private static Dictionary<string, List<(MutableObjectTypeDefinition Type, MutableOutputFieldDefinition Field)>>
        GetGroupingTypes(
            MutableSchemaDefinition schema,
            HashSet<MutableOutputFieldDefinition> groupingFields)
    {
        var referencesByType =
            new Dictionary<string, List<(MutableObjectTypeDefinition, MutableOutputFieldDefinition)>>(
                StringComparer.Ordinal);
        var otherwiseReferencedTypes = new HashSet<string>(StringComparer.Ordinal);

        foreach (var type in schema.Types)
        {
            switch (type)
            {
                case MutableComplexTypeDefinition complexType:
                    foreach (var field in complexType.Fields)
                    {
                        var fieldTypeName = field.Type.AsTypeDefinition().Name;

                        if (complexType is MutableObjectTypeDefinition objectType
                            && groupingFields.Contains(field))
                        {
                            if (!referencesByType.TryGetValue(fieldTypeName, out var references))
                            {
                                references = [];
                                referencesByType.Add(fieldTypeName, references);
                            }

                            references.Add((objectType, field));
                        }
                        else
                        {
                            otherwiseReferencedTypes.Add(fieldTypeName);
                        }
                    }

                    if (complexType is MutableObjectTypeDefinition { Implements.Count: > 0 })
                    {
                        otherwiseReferencedTypes.Add(complexType.Name);
                    }

                    break;

                case MutableUnionTypeDefinition unionType:
                    foreach (var memberType in unionType.Types)
                    {
                        otherwiseReferencedTypes.Add(memberType.Name);
                    }

                    break;
            }
        }

        var groupingTypes =
            new Dictionary<string, List<(MutableObjectTypeDefinition, MutableOutputFieldDefinition)>>(
                StringComparer.Ordinal);
        var visiting = new HashSet<string>(StringComparer.Ordinal);

        foreach (var typeName in referencesByType.Keys)
        {
            IsGroupingType(typeName);
        }

        return groupingTypes;

        bool IsGroupingType(string typeName)
        {
            if (groupingTypes.ContainsKey(typeName))
            {
                return true;
            }

            if (otherwiseReferencedTypes.Contains(typeName)
                || !referencesByType.TryGetValue(typeName, out var references)
                || !visiting.Add(typeName))
            {
                return false;
            }

            foreach (var (declaringType, _) in references)
            {
                if (!schema.IsRootOperationType(declaringType) && !IsGroupingType(declaringType.Name))
                {
                    return false;
                }
            }

            groupingTypes.Add(typeName, references);
            return true;
        }
    }

    /// <summary>
    /// Keeps the grouping fields that lead from the root types to the given grouping type,
    /// marked <c>@shareable</c>.
    /// </summary>
    private static void KeepGroupingPath(
        MutableComplexTypeDefinition type,
        Dictionary<string, List<(MutableObjectTypeDefinition Type, MutableOutputFieldDefinition Field)>>
            groupingTypes,
        SplitPlan plan)
    {
        foreach (var (declaringType, field) in groupingTypes[type.Name])
        {
            if (plan.IsFieldKept(declaringType.Name, field.Name))
            {
                continue;
            }

            plan.KeepField(declaringType, field);
            plan.MarkShareable(declaringType.Name, field.Name);

            if (groupingTypes.ContainsKey(declaringType.Name))
            {
                KeepGroupingPath(declaringType, groupingTypes, plan);
            }
        }
    }

    /// <summary>
    /// Keeps the fields that the selection of a connector provides and records them as a
    /// selection set on the type the connected field returns.
    /// </summary>
    private static void AddProvidedFields(
        ImmutableArray<ConnectorProvidedField> fields,
        SplitPlan plan,
        ProvidedSelectionSet selectionSet)
    {
        var providedFields = new Dictionary<ConnectorProvidedField, ProvidedField>(
            ReferenceEqualityComparer.Instance);

        foreach (var provided in fields)
        {
            plan.KeepField(provided.DeclaringType, provided.Field);

            var parentSet = provided.Parent is null
                ? selectionSet
                : providedFields[provided.Parent].SelectionSet;
            var target = provided.DeclaringType.Name == provided.Type.Name
                ? parentSet
                : parentSet.GetOrAddFragment(provided.DeclaringType.Name);

            providedFields[provided] = target.GetOrAddField(provided.DeclaringType, provided.Field);
        }
    }

    /// <summary>
    /// Plans the parent type of a connector on a non-root type: the key fields of its generated
    /// lookup, the <c>@require</c> arguments those keys replace, and the external parent fields
    /// that the remaining <c>@require</c> arguments read.
    /// </summary>
    private static (string[] KeyFieldNames, ImmutableArray<ConnectorRequirement> Requirements)
        PlanParentType(
            MutableSchemaDefinition schema,
            ConnectorOccurrence occurrence,
            SplitPlan plan)
    {
        var parentType = occurrence.Type;
        var keyFieldNames = new List<string>();
        var requirements = ImmutableArray.CreateBuilder<ConnectorRequirement>();
        var externalFields = new List<(MutableComplexTypeDefinition, MutableOutputFieldDefinition)>();

        foreach (var argument in occurrence.Field.Arguments)
        {
            if (plan.IsArgumentOwnedByAnotherConnector(argument)
                || argument.Directives.FirstOrDefault(Require) is not { } require
                || !require.Arguments.TryGetValue(ArgumentNames.Field, out var value)
                || value is not StringValueNode { Value: { Length: > 0 } map }
                || !TryParse(map, out var selectionMap))
            {
                continue;
            }

            var reads = new RequirementReads(schema);
            reads.Collect(selectionMap, parentType, isParent: true);

            if (reads.IsKey)
            {
                foreach (var fieldName in reads.ParentFieldNames)
                {
                    if (!keyFieldNames.Contains(fieldName))
                    {
                        keyFieldNames.Add(fieldName);
                    }
                }

                requirements.Add(new ConnectorRequirement(argument.Name, map));
                plan.RemoveArgument(argument.Name);
            }
            else
            {
                externalFields.AddRange(reads.Fields);
            }
        }

        if (keyFieldNames.Count == 0)
        {
            keyFieldNames.AddRange(GetLookupKeyFieldNames(schema, parentType));
        }

        foreach (var (type, field) in externalFields)
        {
            plan.KeepField(type, field);

            if (!(type.Name == parentType.Name && keyFieldNames.Contains(field.Name)))
            {
                plan.MarkExternal(type.Name, field.Name);
            }
        }

        foreach (var keyFieldName in keyFieldNames)
        {
            plan.KeepField(parentType, parentType.Fields[keyFieldName]);
        }

        return ([.. keyFieldNames], requirements.ToImmutable());
    }

    /// <summary>
    /// Gets the fields of the parent type that the arguments of its first lookup in the
    /// authored schema map to.
    /// </summary>
    private static List<string> GetLookupKeyFieldNames(
        MutableSchemaDefinition schema,
        MutableComplexTypeDefinition parentType)
    {
        var keyFieldNames = new List<string>();
        var lookup = schema.QueryType?.Fields.AsEnumerable().FirstOrDefault(
            f => f.Directives.ContainsName(Lookup)
                && f.Type.AsTypeDefinition().Name == parentType.Name);

        if (lookup is null)
        {
            return keyFieldNames;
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

        return keyFieldNames;
    }

    private static string? GetPlainFieldName(string fieldSelectionMap)
    {
        if (TryParse(fieldSelectionMap, out var selectionMap)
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

    private static bool TryParse(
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

    private static bool IsKeyField(MutableComplexTypeDefinition type, string fieldName)
        => type.Fields.TryGetField(fieldName, out var field) && IsKeyField(field);

    private static bool IsKeyField(MutableOutputFieldDefinition field)
        => field.Arguments.AsEnumerable().All(a => a.Directives.ContainsName(Require))
            && field.Type.AsTypeDefinition() is MutableScalarTypeDefinition or MutableEnumTypeDefinition;

    /// <summary>
    /// Declares the parent type fields that the selection of the connector returns, other than
    /// the key fields, as <c>@external</c> and provides them on the connected field.
    /// </summary>
    private static void PlanProvidedParentFields(
        ProvidedSelectionSet providedSelections,
        string[] keyFieldNames,
        SplitPlan plan)
    {
        var occurrence = plan.Occurrence;

        bool IsProvidedParentField(ProvidedField providedField)
            => providedField.DeclaringType.Name == occurrence.Type.Name
                && providedField.Field.Name != occurrence.Field.Name
                && !keyFieldNames.Contains(providedField.Field.Name);

        MarkExternal(providedSelections);

        var builder = new StringBuilder();

        if (WriteProvides(builder, providedSelections, writeAll: false))
        {
            plan.Provides = builder.ToString();
        }

        void MarkExternal(ProvidedSelectionSet selectionSet)
        {
            foreach (var providedField in selectionSet.Fields)
            {
                if (IsProvidedParentField(providedField))
                {
                    plan.MarkExternal(providedField.DeclaringType.Name, providedField.Field.Name);
                }

                MarkExternal(providedField.SelectionSet);
            }

            foreach (var (_, fragment) in selectionSet.Fragments)
            {
                MarkExternal(fragment);
            }
        }

        bool WriteProvides(StringBuilder text, ProvidedSelectionSet selectionSet, bool writeAll)
        {
            var written = false;

            foreach (var providedField in selectionSet.Fields)
            {
                var writeField = writeAll || IsProvidedParentField(providedField);
                var isComposite = providedField.Field.Type.AsTypeDefinition() is not
                    (MutableScalarTypeDefinition or MutableEnumTypeDefinition);
                var selections = new StringBuilder();
                var hasSelections = WriteProvides(selections, providedField.SelectionSet, writeField);

                if (isComposite ? !hasSelections : !writeField)
                {
                    continue;
                }

                AppendSelection(text, ref written, providedField.Field.Name, selections, hasSelections);
            }

            foreach (var (typeName, fragment) in selectionSet.Fragments)
            {
                var selections = new StringBuilder();

                if (WriteProvides(selections, fragment, writeAll))
                {
                    AppendSelection(text, ref written, $"... on {typeName}", selections, hasSelections: true);
                }
            }

            return written;
        }

        static void AppendSelection(
            StringBuilder text,
            ref bool written,
            string selection,
            StringBuilder selections,
            bool hasSelections)
        {
            if (written)
            {
                text.Append(' ');
            }

            text.Append(selection);

            if (hasSelections)
            {
                text.Append(" { ").Append(selections).Append(" }");
            }

            written = true;
        }
    }

    private static DocumentNode CreateDocument(
        MutableSchemaDefinition schema,
        DocumentNode document,
        SplitPlan plan)
    {
        var definitions = new List<IDefinitionNode>();
        var hasSchemaDefinition = false;

        foreach (var definition in document.Definitions)
        {
            switch (definition)
            {
                case SchemaDefinitionNode schemaDefinition:
                    hasSchemaDefinition = true;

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
                            .WithFields(FilterFields(objectType.Name.Value, objectType.Fields, plan))
                            .WithInterfaces(FilterNamedTypes(objectType.Interfaces, plan))
                            .WithDirectives(
                                FilterKeys(schema, objectType.Name.Value, objectType.Directives, plan)));
                    break;

                case InterfaceTypeDefinitionNode interfaceType when plan.IsTypeKept(interfaceType.Name.Value):
                    definitions.Add(
                        interfaceType
                            .WithFields(FilterFields(interfaceType.Name.Value, interfaceType.Fields, plan))
                            .WithInterfaces(FilterNamedTypes(interfaceType.Interfaces, plan))
                            .WithDirectives(
                                FilterKeys(schema, interfaceType.Name.Value, interfaceType.Directives, plan)));
                    break;

                case ObjectTypeExtensionNode objectExtension
                    when plan.IsTypeKept(objectExtension.Name.Value):
                    definitions.Add(
                        objectExtension
                            .WithFields(
                                FilterFields(
                                    objectExtension.Name.Value,
                                    objectExtension.Fields,
                                    plan))
                            .WithInterfaces(FilterNamedTypes(objectExtension.Interfaces, plan))
                            .WithDirectives(
                                FilterKeys(
                                    schema,
                                    objectExtension.Name.Value,
                                    objectExtension.Directives,
                                    plan)));
                    break;

                case InterfaceTypeExtensionNode interfaceExtension
                    when plan.IsTypeKept(interfaceExtension.Name.Value):
                    definitions.Add(
                        interfaceExtension
                            .WithFields(
                                FilterFields(
                                    interfaceExtension.Name.Value,
                                    interfaceExtension.Fields,
                                    plan))
                            .WithInterfaces(FilterNamedTypes(interfaceExtension.Interfaces, plan))
                            .WithDirectives(
                                FilterKeys(
                                    schema,
                                    interfaceExtension.Name.Value,
                                    interfaceExtension.Directives,
                                    plan)));
                    break;

                case UnionTypeDefinitionNode unionType when plan.IsTypeKept(unionType.Name.Value):
                    definitions.Add(unionType.WithTypes(FilterNamedTypes(unionType.Types, plan)));
                    break;

                case UnionTypeExtensionNode unionExtension
                    when plan.IsTypeKept(unionExtension.Name.Value):
                    definitions.Add(
                        unionExtension.WithTypes(FilterNamedTypes(unionExtension.Types, plan)));
                    break;

                case INamedSyntaxNode namedType
                    and (InputObjectTypeDefinitionNode
                        or EnumTypeDefinitionNode
                        or ScalarTypeDefinitionNode
                        or InputObjectTypeExtensionNode
                        or EnumTypeExtensionNode
                        or ScalarTypeExtensionNode)
                    when plan.IsTypeKept(namedType.Name.Value):
                    definitions.Add(definition);
                    break;

                case DirectiveDefinitionNode directiveDefinition
                    when !FusionBuiltIns.SourceSchemaDirectives.ContainsKey(directiveDefinition.Name.Value):
                    definitions.Add(definition);
                    break;
            }
        }

        // A schema without a root operation type is formatted without a schema definition, so
        // its directives are carried over on a schema extension.
        if (!hasSchemaDefinition && schema.Directives.Count > 0)
        {
            var directives = new List<DirectiveNode>(schema.Directives.Count);

            foreach (var directive in schema.Directives)
            {
                directives.Add(directive.ToSyntaxNode());
            }

            definitions.Insert(0, new SchemaExtensionNode(null, directives, []));
        }

        return new DocumentNode(definitions);
    }

    private static List<FieldDefinitionNode> FilterFields(
        string typeName,
        IReadOnlyList<FieldDefinitionNode> fields,
        SplitPlan plan)
    {
        var occurrence = plan.Occurrence;
        var keptFields = new List<FieldDefinitionNode>();

        foreach (var field in fields)
        {
            var fieldName = field.Name.Value;

            if (!plan.IsFieldKept(typeName, fieldName))
            {
                continue;
            }

            var isConnectedField =
                typeName == occurrence.Type.Name
                && fieldName == occurrence.Field.Name;
            var directives = new List<DirectiveNode>();
            var index = 0;

            foreach (var directive in field.Directives)
            {
                if (isConnectedField && plan.RemoveLookup && directive.Name.Value == Lookup)
                {
                    continue;
                }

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

            if (plan.IsFieldExternal(typeName, fieldName)
                && !directives.Exists(d => d.Name.Value == External))
            {
                directives.Add(new DirectiveNode(External));
            }

            if (plan.IsFieldShareable(typeName, fieldName)
                && !directives.Exists(d => d.Name.Value == Shareable))
            {
                directives.Add(new DirectiveNode(Shareable));
            }

            if (isConnectedField && plan.Provides is { } provides)
            {
                directives.Add(
                    new DirectiveNode(Provides, new LanguageArgumentNode(ArgumentNames.Fields, provides)));
            }

            // The @require arguments of another connected field belong to its own connector.
            var arguments = isConnectedField
                ? field.Arguments.Where(a => !plan.IsArgumentRemoved(a.Name.Value)
                    && !plan.IsArgumentOwnedByAnotherConnector(
                        occurrence.Field.Arguments[a.Name.Value]))
                : field.Arguments.Where(a => !a.Directives.Any(d => d.Name.Value == Require));

            if (isConnectedField && plan.RemoveLookup)
            {
                arguments = arguments.Select(a => a.WithDirectives([.. a.Directives.Where(d => d.Name.Value != Is)]));
            }

            keptFields.Add(field.WithArguments([.. arguments]).WithDirectives(directives));
        }

        return keptFields;
    }

    /// <summary>
    /// Removes the <c>@key</c> directives whose fields are not all kept on the generated type.
    /// </summary>
    private static List<DirectiveNode> FilterKeys(
        MutableSchemaDefinition schema,
        string typeName,
        IReadOnlyList<DirectiveNode> directives,
        SplitPlan plan)
    {
        var keptDirectives = new List<DirectiveNode>(directives.Count);

        foreach (var directive in directives)
        {
            if (directive.Name.Value == Key
                && (directive.Arguments.FirstOrDefault(a => a.Name.Value == ArgumentNames.Fields)?.Value
                        is not StringValueNode { Value: var fields }
                    || !IsKeyKept(schema, typeName, fields, plan)))
            {
                continue;
            }

            keptDirectives.Add(directive);
        }

        return keptDirectives;
    }

    private static bool IsKeyKept(
        MutableSchemaDefinition schema,
        string typeName,
        string fields,
        SplitPlan plan)
    {
        SelectionSetNode selectionSet;

        try
        {
            selectionSet = Utf8GraphQLParser.Syntax.ParseSelectionSet($"{{ {fields} }}");
        }
        catch (SyntaxException)
        {
            return false;
        }

        return IsSelectionSetKept(selectionSet, typeName);

        bool IsSelectionSetKept(SelectionSetNode selections, string declaringTypeName)
        {
            foreach (var selection in selections.Selections)
            {
                switch (selection)
                {
                    case FieldNode field:
                        if (!plan.IsFieldKept(declaringTypeName, field.Name.Value))
                        {
                            return false;
                        }

                        if (field.SelectionSet is not null
                            && (!schema.Types.TryGetType<MutableComplexTypeDefinition>(
                                    declaringTypeName,
                                    out var complexType)
                                || !complexType.Fields.TryGetField(field.Name.Value, out var fieldDefinition)
                                || !IsSelectionSetKept(
                                    field.SelectionSet,
                                    fieldDefinition.Type.AsTypeDefinition().Name)))
                        {
                            return false;
                        }

                        break;

                    case InlineFragmentNode fragment:
                        if (!IsSelectionSetKept(
                            fragment.SelectionSet,
                            fragment.TypeCondition?.Name.Value ?? declaringTypeName))
                        {
                            return false;
                        }

                        break;

                    default:
                        return false;
                }
            }

            return true;
        }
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
    /// The fields of the authored schema that a <c>@require</c> map reads.
    /// </summary>
    private sealed class RequirementReads(MutableSchemaDefinition schema)
    {
        private bool _readsContext;
        private bool _readsBeyondParentLeafFields;

        /// <summary>
        /// Gets every field that the map reads, at any depth.
        /// </summary>
        public List<(MutableComplexTypeDefinition Type, MutableOutputFieldDefinition Field)> Fields { get; } = [];

        /// <summary>
        /// Gets the names of the parent type fields that the map reads directly.
        /// </summary>
        public List<string> ParentFieldNames { get; } = [];

        /// <summary>
        /// Gets a value indicating whether the map reads only leaf fields of the parent type,
        /// so that those fields can key the generated lookup.
        /// </summary>
        public bool IsKey => !_readsContext && !_readsBeyondParentLeafFields && ParentFieldNames.Count > 0;

        public void Collect(IValueSelectionNode selection, ITypeDefinition type, bool isParent)
        {
            switch (selection)
            {
                case PathNode path:
                    CollectPath(path, type, isParent);
                    break;

                case PathObjectValueSelectionNode pathObjectSelection:
                    if (CollectPath(pathObjectSelection.Path, type, isParent) is { } objectType)
                    {
                        Collect(pathObjectSelection.ObjectValueSelection, objectType, isParent: false);
                    }

                    break;

                case PathListValueSelectionNode pathListSelection:
                    if (CollectPath(pathListSelection.Path, type, isParent) is { } elementType)
                    {
                        Collect(pathListSelection.ListValueSelection, elementType, isParent: false);
                    }

                    break;

                case ObjectValueSelectionNode objectSelection:
                    foreach (var fieldSelection in objectSelection.Fields)
                    {
                        if (fieldSelection.ValueSelection is { } valueSelection)
                        {
                            Collect(valueSelection, type, isParent);
                        }
                        else
                        {
                            CollectSegment(
                                new PathSegmentNode(
                                    null,
                                    fieldSelection.Name,
                                    fieldSelection.Arguments,
                                    null,
                                    null),
                                type,
                                isParent);
                        }
                    }

                    break;

                case ListValueSelectionNode listSelection:
                    Collect(listSelection.ElementSelection, type, isParent);
                    break;

                case ChoiceValueSelectionNode choiceSelection:
                    foreach (var branch in choiceSelection.Branches)
                    {
                        Collect(branch, type, isParent);
                    }

                    break;
            }
        }

        private ITypeDefinition? CollectPath(PathNode path, ITypeDefinition type, bool isParent)
        {
            if (path.ContextName is not null)
            {
                _readsContext = true;
                return null;
            }

            if (path.TypeName is { } typeName)
            {
                if (!schema.Types.TryGetType(typeName.Value, out var castType))
                {
                    _readsBeyondParentLeafFields = true;
                    return null;
                }

                type = castType;
            }

            return CollectSegment(path.PathSegment, type, isParent);
        }

        private ITypeDefinition? CollectSegment(PathSegmentNode segment, ITypeDefinition type, bool isParent)
        {
            if (type is not MutableComplexTypeDefinition complexType
                || !complexType.Fields.TryGetField(segment.FieldName.Value, out var field))
            {
                _readsBeyondParentLeafFields = true;
                return null;
            }

            Fields.Add((complexType, field));

            if (isParent)
            {
                if (!ParentFieldNames.Contains(field.Name))
                {
                    ParentFieldNames.Add(field.Name);
                }

                if (!IsKeyField(field) || segment.Arguments.Length > 0 || segment.PathSegment is not null)
                {
                    _readsBeyondParentLeafFields = true;
                }
            }

            var fieldType = field.Type.AsTypeDefinition();

            if (segment.TypeName is { } typeName)
            {
                if (!schema.Types.TryGetType(typeName.Value, out var castType))
                {
                    _readsBeyondParentLeafFields = true;
                    return null;
                }

                fieldType = castType;
            }

            return segment.PathSegment is { } next
                ? CollectSegment(next, fieldType, isParent: false)
                : fieldType;
        }
    }

    /// <summary>
    /// The fields that the selection of a connector returns, as a selection set on the type
    /// the connected field returns.
    /// </summary>
    private sealed class ProvidedSelectionSet
    {
        private readonly List<ProvidedField> _fields = [];
        private readonly List<(string TypeName, ProvidedSelectionSet SelectionSet)> _fragments = [];

        public IReadOnlyList<ProvidedField> Fields => _fields;

        public IReadOnlyList<(string TypeName, ProvidedSelectionSet SelectionSet)> Fragments => _fragments;

        public bool Covers(ProvidedSelectionSet other)
            => other._fields.All(f => _fields.Exists(p => p.Field.Name == f.Field.Name
                    && p.SelectionSet.Covers(f.SelectionSet)))
                && other._fragments.All(f => _fragments.Exists(p => p.TypeName == f.TypeName
                    && p.SelectionSet.Covers(f.SelectionSet)));

        public ProvidedField GetOrAddField(
            MutableComplexTypeDefinition declaringType,
            MutableOutputFieldDefinition field)
        {
            var providedField = _fields.Find(f => f.Field.Name == field.Name);

            if (providedField is null)
            {
                providedField = new ProvidedField(declaringType, field);
                _fields.Add(providedField);
            }

            return providedField;
        }

        public ProvidedSelectionSet GetOrAddFragment(string typeName)
        {
            foreach (var fragment in _fragments)
            {
                if (fragment.TypeName == typeName)
                {
                    return fragment.SelectionSet;
                }
            }

            var selectionSet = new ProvidedSelectionSet();
            _fragments.Add((typeName, selectionSet));
            return selectionSet;
        }
    }

    private sealed class ProvidedField(
        MutableComplexTypeDefinition declaringType,
        MutableOutputFieldDefinition field)
    {
        public MutableComplexTypeDefinition DeclaringType { get; } = declaringType;

        public MutableOutputFieldDefinition Field { get; } = field;

        public ProvidedSelectionSet SelectionSet { get; } = new();
    }

    /// <summary>
    /// The types and fields of the authored schema that one generated schema keeps.
    /// </summary>
    private sealed class SplitPlan(MutableSchemaDefinition schema, ConnectorOccurrence occurrence)
    {
        private readonly Dictionary<string, HashSet<string>> _fields = [with(StringComparer.Ordinal)];
        private readonly HashSet<string> _types = [with(StringComparer.Ordinal)];
        private readonly HashSet<(string, string)> _externalFields = [];
        private readonly HashSet<(string, string)> _shareableFields = [];
        private readonly HashSet<string> _removedArguments = [with(StringComparer.Ordinal)];

        public ConnectorOccurrence Occurrence { get; } = occurrence;

        public bool IsArgumentOwnedByAnotherConnector(MutableInputFieldDefinition argument)
            => schema.Features.Get<TranslatedConnectDirectives>()
                ?.IsArgumentOwnedByAnotherDirective(Occurrence.Directive, argument) == true;

        public bool RemoveLookup { get; set; }

        /// <summary>
        /// Gets or sets the <c>@provides</c> selection of the connected field.
        /// </summary>
        public string? Provides { get; set; }

        public void KeepField(MutableComplexTypeDefinition type, MutableOutputFieldDefinition field)
        {
            if (!_fields.TryGetValue(type.Name, out var fieldNames))
            {
                fieldNames = [with(StringComparer.Ordinal)];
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

        public void MarkShareable(string typeName, string fieldName)
            => _shareableFields.Add((typeName, fieldName));

        public bool IsFieldShareable(string typeName, string fieldName)
            => _shareableFields.Contains((typeName, fieldName));

        public void RemoveArgument(string argumentName)
            => _removedArguments.Add(argumentName);

        public bool IsArgumentRemoved(string argumentName)
            => _removedArguments.Contains(argumentName);

        /// <summary>
        /// Drops the kept fields that return a composite type without kept fields, then keeps
        /// every type that a kept field, argument, input field or user directive definition
        /// refers to.
        /// </summary>
        public void CompleteTypes()
        {
            RemoveFieldsOfEmptyTypes();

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
                                if (!IsArgumentRemoved(complexType, field, argument))
                                {
                                    Enqueue(argument.Type.AsTypeDefinition());
                                }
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
                if (!FusionBuiltIns.IsBuiltInConnectorType(type)
                    && !IsEmpty(type)
                    && _types.Add(type.Name))
                {
                    queue.Enqueue(type);
                }
            }
        }

        private bool IsArgumentRemoved(
            MutableComplexTypeDefinition type,
            MutableOutputFieldDefinition field,
            MutableInputFieldDefinition argument)
            => type.Name == Occurrence.Type.Name && field.Name == Occurrence.Field.Name
                ? IsArgumentRemoved(argument.Name)
                : argument.Directives.ContainsName(Require);

        private void RemoveFieldsOfEmptyTypes()
        {
            bool removed;

            do
            {
                removed = false;

                foreach (var (typeName, fieldNames) in _fields)
                {
                    var type = (MutableComplexTypeDefinition)schema.Types[typeName];

                    removed |= fieldNames.RemoveWhere(
                        n => IsEmpty(type.Fields[n].Type.AsTypeDefinition())) > 0;
                }
            }
            while (removed);
        }

        private bool IsEmpty(ITypeDefinition type)
            => type switch
            {
                MutableComplexTypeDefinition complexType =>
                    !_fields.TryGetValue(complexType.Name, out var fieldNames) || fieldNames.Count == 0,
                MutableUnionTypeDefinition unionType => unionType.Types.AsEnumerable().All(IsEmpty),
                _ => false
            };
    }
}
