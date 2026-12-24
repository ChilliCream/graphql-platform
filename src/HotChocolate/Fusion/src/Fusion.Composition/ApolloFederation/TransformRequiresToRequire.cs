using System.Diagnostics.CodeAnalysis;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.ApolloFederation.Properties.FederationResources;

namespace HotChocolate.Fusion.ApolloFederation;

/// <summary>
/// Transforms <c>@requires</c> directives into <c>@require</c> field arguments
/// per the GraphQL Federation specification.
/// </summary>
/// <remarks>
/// <para>
/// Flat requires (e.g., <c>@requires(fields: "price weight")</c>) produce individual
/// scalar arguments with <c>@require(field: "price")</c>.
/// </para>
/// <para>
/// Nested requires (e.g., <c>@requires(fields: "dimensions { size weight }")</c>)
/// produce a generated input object type and a single argument with a FieldSelectionMap
/// object literal: <c>@require(field: "{ size: dimensions.size, weight: dimensions.weight }")</c>.
/// </para>
/// <para>
/// Inline fragments (e.g., <c>@requires(fields: "address { ... on WorkAddress { id } }")</c>)
/// use type conditions in the FieldSelectionMap path and force fields nullable on the
/// generated input type.
/// </para>
/// </remarks>
internal static class TransformRequiresToRequire
{
    /// <summary>
    /// Applies the requires-to-require transformation on the schema.
    /// </summary>
    /// <param name="schema">
    /// The mutable schema definition to transform in place.
    /// </param>
    /// <param name="log">
    /// The composition log that receives an error for every <c>@requires</c> whose selection
    /// cannot be translated. Such a <c>@requires</c> produces no <c>@require</c> argument.
    /// </param>
    public static void Apply(MutableSchemaDefinition schema, ICompositionLog log)
    {
        var requireDef = FusionBuiltIns.SourceSchemaDirectives[WellKnownDirectiveNames.Require];
        var pendingInputTypes = new List<MutableInputObjectTypeDefinition>();

        // Snapshot the types to avoid modifying the collection during iteration.
        var complexTypes = schema.Types
            .OfType<MutableComplexTypeDefinition>()
            .ToList();

        foreach (var type in complexTypes)
        {
            foreach (var field in type.Fields)
            {
                var requiresDirective = field.Directives.FirstOrDefault(
                    FederationDirectiveNames.Requires);

                if (requiresDirective is null)
                {
                    continue;
                }

                var context = new RequiresContext(schema, field, requireDef, log);

                if (type is MutableInterfaceTypeDefinition)
                {
                    context.Report(TransformRequiresToRequire_InterfaceField, type.Name);
                }
                else if (TryParseFields(requiresDirective, out var selectionSet))
                {
                    ProcessSelections(selectionSet, type, context);
                }
                else
                {
                    context.Report(TransformRequiresToRequire_InvalidSelection);
                }

                if (!context.HasErrors)
                {
                    foreach (var argument in context.Arguments)
                    {
                        field.Arguments.Add(argument);
                    }

                    pendingInputTypes.AddRange(context.InputTypes);
                }

                // Remove the @requires directive from the field.
                field.Directives.Remove(requiresDirective);
            }
        }

        // Register all generated input types after iteration is complete.
        foreach (var inputType in pendingInputTypes)
        {
            schema.Types.Add(inputType);
        }
    }

    private static bool TryParseFields(
        Directive requiresDirective,
        [NotNullWhen(true)] out SelectionSetNode? selectionSet)
    {
        selectionSet = null;

        if (!requiresDirective.Arguments.TryGetValue("fields", out var fieldsValue)
            || fieldsValue is not StringValueNode fieldsString)
        {
            return false;
        }

        try
        {
            selectionSet = Utf8GraphQLParser.Syntax.ParseSelectionSet(
                "{ " + fieldsString.Value + " }");
            return true;
        }
        catch (SyntaxException)
        {
            return false;
        }
    }

    private static void ProcessSelections(
        SelectionSetNode selectionSet,
        MutableComplexTypeDefinition declaringType,
        RequiresContext context)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode { SelectionSet.Selections.Count: > 0 } fieldNode:
                    AddInputObjectArgument(fieldNode, declaringType, context);
                    break;

                case FieldNode fieldNode:
                    AddScalarArgument(fieldNode, declaringType, context);
                    break;

                case InlineFragmentNode { TypeCondition: not null } fragment:
                    AddFragmentArguments(fragment, declaringType, context);
                    break;

                default:
                    ReportUnsupportedSelection(selection, context);
                    break;
            }
        }
    }

    /// <summary>
    /// Creates a scalar argument for a leaf field in the requires selection.
    /// </summary>
    private static void AddScalarArgument(
        FieldNode fieldNode,
        MutableComplexTypeDefinition declaringType,
        RequiresContext context)
    {
        if (!TryGetLeafField(fieldNode, declaringType, context, out _, out var inputType))
        {
            return;
        }

        var fieldName = fieldNode.Name.Value;
        var fieldSelection = FormatFieldSelection(fieldNode);

        if (!context.Claim(context.ArgumentKeys, fieldName, fieldSelection))
        {
            return;
        }

        // @require arguments are gateway-supplied and stripped from the public schema, so they are
        // generated nullable. A non-null additional argument would also violate the interface
        // argument rules for the field it is added to.
        context.AddArgument(fieldName, StripNonNull(inputType), fieldSelection);
    }

    /// <summary>
    /// Creates an input object type and argument for a nested field in the requires
    /// selection. The generated input type is named with a hash suffix for uniqueness
    /// and is stripped by composition since it is only referenced by <c>@require</c>
    /// arguments.
    /// </summary>
    private static void AddInputObjectArgument(
        FieldNode fieldNode,
        MutableComplexTypeDefinition declaringType,
        RequiresContext context)
    {
        if (!TryGetCompositeField(fieldNode, declaringType, context, out var sourceField, out var nestedType))
        {
            return;
        }

        var fieldName = fieldNode.Name.Value;

        if (!context.Claim(context.ArgumentKeys, fieldName, fieldNode.ToString(indented: false)))
        {
            return;
        }

        // Detect whether the source field is a list type (e.g. [Product] or [Product!]!).
        var isList = sourceField.Type.NullableType() is ListType;

        var fieldSelection = FormatFieldSelection(fieldNode);
        var hash = ComputeHash(declaringType.Name, context.TargetField.Name, fieldSelection);
        var inputTypeName = $"{nestedType.Name}Input_{hash}";
        var inputType = new MutableInputObjectTypeDefinition(inputTypeName);
        var claimedFields = new Dictionary<string, string>(StringComparer.Ordinal);
        var fieldMappings = new List<(string InputFieldName, string SourcePath)>();

        // When the source field is nullable, any field reached through it must also
        // be nullable on the input type since the path may yield null at runtime.
        var forceNullable = sourceField.Type is not NonNullType;

        // For list types, paths inside the list bracket are relative to each element,
        // so we pass an empty prefix. For non-list types, paths are absolute from the
        // declaring type, so we pass the field selection as the prefix.
        CollectInputFields(
            fieldNode.SelectionSet!,
            nestedType,
            inputType,
            isList ? string.Empty : fieldSelection,
            typeCondition: null,
            forceNullable,
            pathIsExternal: IsExternal(sourceField),
            claimedFields,
            fieldMappings,
            inputTypeName,
            context);

        context.InputTypes.Add(inputType);

        var fieldSelectionMap = isList
            ? BuildListFieldSelectionMap(fieldSelection, fieldMappings)
            : BuildFieldSelectionMap(fieldMappings);

        var argType = (IInputType)RebuildTypeWrapping(sourceField.Type, inputType);

        // @require arguments are gateway-supplied and stripped from the public schema, so they are
        // generated nullable. A non-null additional argument would also violate the interface
        // argument rules for the field it is added to.
        context.AddArgument(fieldName, StripNonNull(argType), fieldSelectionMap);
    }

    /// <summary>
    /// Handles top-level inline fragments in the requires selection by creating
    /// scalar arguments with type-conditioned paths, forced nullable.
    /// </summary>
    private static void AddFragmentArguments(
        InlineFragmentNode fragment,
        MutableComplexTypeDefinition declaringType,
        RequiresContext context)
    {
        if (!TryGetTypeCondition(fragment, context, out var concreteType))
        {
            return;
        }

        var typeName = concreteType.Name;

        foreach (var selection in fragment.SelectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode { SelectionSet: null or { Selections.Count: 0 } } leafField:
                    if (!TryGetLeafField(leafField, concreteType, context, out _, out var inputType))
                    {
                        break;
                    }

                    var leafName = leafField.Name.Value;
                    var path = $"<{typeName}>.{FormatFieldSelection(leafField)}";

                    if (!context.Claim(context.ArgumentKeys, leafName, path))
                    {
                        break;
                    }

                    context.AddArgument(leafName, StripNonNull(inputType), path);
                    break;

                case FieldNode { SelectionSet.Selections.Count: > 0 } nestedField:
                    if (!TryGetCompositeField(
                            nestedField, concreteType, context, out var sourceField, out var innerType))
                    {
                        break;
                    }

                    var nestedFieldName = nestedField.Name.Value;
                    var nestedFieldSelection = FormatFieldSelection(nestedField);

                    if (!context.Claim(
                            context.ArgumentKeys,
                            nestedFieldName,
                            $"<{typeName}>.{nestedField.ToString(indented: false)}"))
                    {
                        break;
                    }

                    var hash = ComputeHash(
                        declaringType.Name, context.TargetField.Name, nestedFieldSelection);
                    var inputTypeName = $"{innerType.Name}Input_{hash}";
                    var inputObj = new MutableInputObjectTypeDefinition(inputTypeName);
                    var claimedFields = new Dictionary<string, string>(StringComparer.Ordinal);
                    var fieldMappings =
                        new List<(string InputFieldName, string SourcePath)>();

                    CollectInputFields(
                        nestedField.SelectionSet,
                        innerType,
                        inputObj,
                        $"<{typeName}>.{nestedFieldSelection}",
                        typeCondition: null,
                        forceNullable: true,
                        pathIsExternal: IsExternal(sourceField),
                        claimedFields,
                        fieldMappings,
                        inputTypeName,
                        context);

                    context.InputTypes.Add(inputObj);

                    context.AddArgument(
                        nestedFieldName,
                        (IInputType)(IType)inputObj,
                        BuildFieldSelectionMap(fieldMappings));
                    break;

                case InlineFragmentNode { TypeCondition: not null }:
                    context.Report(TransformRequiresToRequire_NestedInlineFragment, typeName);
                    break;

                default:
                    ReportUnsupportedSelection(selection, context);
                    break;
            }
        }
    }

    /// <summary>
    /// Recursively walks a selection set to populate an input object type with fields
    /// and collect FieldSelectionMap path mappings.
    /// </summary>
    private static void CollectInputFields(
        SelectionSetNode selectionSet,
        MutableComplexTypeDefinition currentType,
        MutableInputObjectTypeDefinition inputType,
        string pathPrefix,
        string? typeCondition,
        bool forceNullable,
        bool pathIsExternal,
        Dictionary<string, string> claimedFields,
        List<(string InputFieldName, string SourcePath)> fieldMappings,
        string parentInputName,
        RequiresContext context)
    {
        foreach (var selection in selectionSet.Selections)
        {
            switch (selection)
            {
                case FieldNode { SelectionSet: null or { Selections.Count: 0 } } leafField:
                {
                    if (!TryGetLeafField(leafField, currentType, context, out var sourceField, out var fieldType))
                    {
                        break;
                    }

                    var fieldName = leafField.Name.Value;
                    var fieldSelection = FormatFieldSelection(leafField);

                    var path = string.IsNullOrEmpty(pathPrefix)
                        ? typeCondition != null
                            ? $"<{typeCondition}>.{fieldSelection}"
                            : fieldSelection
                        : typeCondition != null
                            ? $"{pathPrefix}<{typeCondition}>.{fieldSelection}"
                            : $"{pathPrefix}.{fieldSelection}";

                    if (!context.Claim(claimedFields, fieldName, path))
                    {
                        break;
                    }

                    if (pathIsExternal
                        && currentType is MutableObjectTypeDefinition
                        && !IsKeyField(currentType, fieldName))
                    {
                        ApplyExternalDirective(sourceField);
                    }

                    var actualType = forceNullable
                        ? StripNonNull(fieldType)
                        : fieldType;

                    var inputField = new MutableInputFieldDefinition(fieldName, actualType);

                    inputType.Fields.Add(inputField);
                    fieldMappings.Add((fieldName, path));
                    break;
                }

                case FieldNode { SelectionSet.Selections.Count: > 0 } nestedField:
                {
                    if (!TryGetCompositeField(
                            nestedField, currentType, context, out var pathField, out var innerType))
                    {
                        break;
                    }

                    var fieldName = nestedField.Name.Value;
                    var fieldSelection = FormatFieldSelection(nestedField);

                    var newPath = string.IsNullOrEmpty(pathPrefix)
                        ? typeCondition != null
                            ? $"<{typeCondition}>.{fieldSelection}"
                            : fieldSelection
                        : typeCondition != null
                            ? $"{pathPrefix}<{typeCondition}>.{fieldSelection}"
                            : $"{pathPrefix}.{fieldSelection}";

                    // A list-typed intermediate cannot be flattened into a dotted path: the
                    // FieldSelectionMap has to map over the list with `path[{ ... }]` syntax, and
                    // the input field becomes a list of a nested input object whose paths are
                    // relative to each element. A non-list intermediate keeps flattening into the
                    // current input object.
                    if (pathField.Type.NullableType() is ListType)
                    {
                        if (!context.Claim(
                                claimedFields,
                                fieldName,
                                $"{newPath} {nestedField.SelectionSet.ToString(indented: false)}"))
                        {
                            break;
                        }

                        var elementInputName =
                            $"{innerType.Name}Input_"
                            + ComputeHash(parentInputName, newPath, fieldName);
                        var elementInput =
                            new MutableInputObjectTypeDefinition(elementInputName);
                        var elementClaimedFields = new Dictionary<string, string>(StringComparer.Ordinal);
                        var elementMappings =
                            new List<(string InputFieldName, string SourcePath)>();

                        CollectInputFields(
                            nestedField.SelectionSet,
                            innerType,
                            elementInput,
                            pathPrefix: string.Empty,
                            typeCondition: null,
                            forceNullable,
                            pathIsExternal || IsExternal(pathField),
                            elementClaimedFields,
                            elementMappings,
                            elementInputName,
                            context);

                        context.InputTypes.Add(elementInput);

                        inputType.Fields.Add(
                            new MutableInputFieldDefinition(fieldName, new ListType(elementInput)));

                        var innerMap = string.Join(
                            ", ",
                            elementMappings.Select(m => $"{m.InputFieldName}: {m.SourcePath}"));
                        fieldMappings.Add((fieldName, $"{newPath}[{{ {innerMap} }}]"));
                        break;
                    }

                    CollectInputFields(
                        nestedField.SelectionSet,
                        innerType,
                        inputType,
                        newPath,
                        typeCondition: null,
                        forceNullable,
                        pathIsExternal || IsExternal(pathField),
                        claimedFields,
                        fieldMappings,
                        parentInputName,
                        context);
                    break;
                }

                case InlineFragmentNode { TypeCondition: not null } fragment:
                    if (!TryGetTypeCondition(fragment, context, out var concreteType))
                    {
                        break;
                    }

                    CollectInputFields(
                        fragment.SelectionSet,
                        concreteType,
                        inputType,
                        pathPrefix,
                        concreteType.Name,
                        forceNullable: true,
                        pathIsExternal,
                        claimedFields,
                        fieldMappings,
                        parentInputName,
                        context);
                    break;

                default:
                    ReportUnsupportedSelection(selection, context);
                    break;
            }
        }
    }

    private static bool TryGetSourceField(
        FieldNode fieldNode,
        MutableComplexTypeDefinition type,
        RequiresContext context,
        [NotNullWhen(true)] out MutableOutputFieldDefinition? sourceField)
    {
        var fieldName = fieldNode.Name.Value;

        if (fieldName.Equals(WellKnownFieldNames.TypeName, StringComparison.Ordinal))
        {
            sourceField = null;
            context.Report(TransformRequiresToRequire_Typename, type.Name);
            return false;
        }

        if (!type.Fields.TryGetField(fieldName, out sourceField))
        {
            context.Report(TransformRequiresToRequire_UnknownField, fieldName, type.Name);
            return false;
        }

        return true;
    }

    private static bool TryGetLeafField(
        FieldNode fieldNode,
        MutableComplexTypeDefinition type,
        RequiresContext context,
        [NotNullWhen(true)] out MutableOutputFieldDefinition? sourceField,
        [NotNullWhen(true)] out IInputType? inputType)
    {
        inputType = null;

        if (!TryGetSourceField(fieldNode, type, context, out sourceField))
        {
            return false;
        }

        if (sourceField.Type is not IInputType fieldType)
        {
            context.Report(
                TransformRequiresToRequire_CompositeFieldWithoutSelectionSet,
                sourceField.Name,
                sourceField.Type.NamedType().Name);
            return false;
        }

        inputType = fieldType;
        return true;
    }

    private static bool TryGetCompositeField(
        FieldNode fieldNode,
        MutableComplexTypeDefinition type,
        RequiresContext context,
        [NotNullWhen(true)] out MutableOutputFieldDefinition? sourceField,
        [NotNullWhen(true)] out MutableComplexTypeDefinition? fieldType)
    {
        fieldType = null;

        if (!TryGetSourceField(fieldNode, type, context, out sourceField))
        {
            return false;
        }

        var namedType = sourceField.Type.NamedType();

        if (!context.Schema.Types.TryGetType<MutableComplexTypeDefinition>(namedType.Name, out fieldType))
        {
            context.Report(TransformRequiresToRequire_SelectionOnNonCompositeType, namedType.Name);
            return false;
        }

        return true;
    }

    private static bool TryGetTypeCondition(
        InlineFragmentNode fragment,
        RequiresContext context,
        [NotNullWhen(true)] out MutableComplexTypeDefinition? type)
    {
        var typeName = fragment.TypeCondition!.Name.Value;

        if (!context.Schema.Types.TryGetType<MutableComplexTypeDefinition>(typeName, out type))
        {
            context.Report(TransformRequiresToRequire_InvalidTypeCondition, typeName);
            return false;
        }

        return true;
    }

    private static void ReportUnsupportedSelection(ISelectionNode selection, RequiresContext context)
    {
        if (selection is InlineFragmentNode)
        {
            context.Report(TransformRequiresToRequire_InlineFragmentWithoutTypeCondition);
            return;
        }

        // A fragment spread has no fragment definition to refer to in a field set.
        context.Report(TransformRequiresToRequire_InvalidSelection);
    }

    private static string BuildFieldSelectionMap(
        List<(string InputFieldName, string SourcePath)> fieldMappings)
    {
        var parts = fieldMappings.Select(m => $"{m.InputFieldName}: {m.SourcePath}");
        return "{ " + string.Join(", ", parts) + " }";
    }

    /// <summary>
    /// Builds a FieldSelectionMap with list syntax for list-typed requires fields.
    /// For example: <c>similar[{ id: id }]</c>
    /// </summary>
    private static string BuildListFieldSelectionMap(
        string fieldSelection,
        List<(string InputFieldName, string SourcePath)> fieldMappings)
    {
        var parts = fieldMappings.Select(m => $"{m.InputFieldName}: {m.SourcePath}");
        return fieldSelection + "[{ " + string.Join(", ", parts) + " }]";
    }

    internal static string FormatFieldSelection(FieldNode fieldNode)
    {
        if (fieldNode.Arguments.Count == 0)
        {
            return fieldNode.Name.Value;
        }

        var arguments = fieldNode.Arguments.Select(a => a.ToString(indented: false));

        return $"{fieldNode.Name.Value}({string.Join(", ", arguments)})";
    }

    private static bool IsExternal(MutableOutputFieldDefinition field)
        => field.Directives.ContainsName(WellKnownDirectiveNames.External);

    private static void ApplyExternalDirective(MutableOutputFieldDefinition field)
    {
        if (!IsExternal(field))
        {
            var externalDirectiveDefinition =
                FusionBuiltIns.SourceSchemaDirectives[WellKnownDirectiveNames.External];

            field.Directives.Add(new Directive(externalDirectiveDefinition));
        }
    }

    private static bool IsKeyField(
        MutableComplexTypeDefinition type,
        string fieldName)
    {
        foreach (var keyDirective in type.GetKeyDirectives())
        {
            if (!keyDirective.Arguments.TryGetValue("fields", out var fieldsValue)
                || fieldsValue is not StringValueNode fieldsString)
            {
                continue;
            }

            SelectionSetNode selectionSet;

            try
            {
                selectionSet = Utf8GraphQLParser.Syntax.ParseSelectionSet(
                    "{ " + fieldsString.Value + " }");
            }
            catch (SyntaxException)
            {
                continue;
            }

            foreach (var selection in selectionSet.Selections)
            {
                if (selection is FieldNode keyField
                    && keyField.Name.Value.Equals(fieldName, StringComparison.Ordinal))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static IInputType StripNonNull(IInputType type)
    {
        if (type is NonNullType nonNull
            && nonNull.NullableType is IInputType nullable)
        {
            return nullable;
        }

        return type;
    }

    /// <summary>
    /// Rebuilds the type wrapping (NonNull, List) from the source type around the
    /// replacement named type. For example, if the source is [Product!]! and the
    /// replacement is ProductInput_hash, the result is [ProductInput_hash!]!.
    /// </summary>
    private static IType RebuildTypeWrapping(
        IType sourceType, MutableInputObjectTypeDefinition replacement)
    {
        return Rebuild(sourceType);

        IType Rebuild(IType type)
        {
            return type switch
            {
                NonNullType nonNull => new NonNullType(Rebuild(nonNull.NullableType)),
                ListType list => new ListType(Rebuild(list.ElementType)),
                _ => replacement
            };
        }
    }

    private static uint ComputeHash(
        string declaringType, string fieldName, string argName)
    {
        unchecked
        {
            var hash = 2166136261u;

            foreach (var c in declaringType)
            {
                hash = (hash ^ c) * 16777619u;
            }

            hash ^= 31u;

            foreach (var c in fieldName)
            {
                hash = (hash ^ c) * 16777619u;
            }

            hash ^= 31u;

            foreach (var c in argName)
            {
                hash = (hash ^ c) * 16777619u;
            }

            return hash;
        }
    }

    /// <summary>
    /// Collects the <c>@require</c> arguments and input types of one <c>@requires</c>
    /// directive and reports the selections that cannot be translated.
    /// </summary>
    private sealed class RequiresContext(
        MutableSchemaDefinition schema,
        MutableOutputFieldDefinition targetField,
        MutableDirectiveDefinition requireDefinition,
        ICompositionLog log)
    {
        public MutableSchemaDefinition Schema { get; } = schema;

        public MutableOutputFieldDefinition TargetField { get; } = targetField;

        public List<MutableInputFieldDefinition> Arguments { get; } = [];

        public Dictionary<string, string> ArgumentKeys { get; } = [with(StringComparer.Ordinal)];

        public List<MutableInputObjectTypeDefinition> InputTypes { get; } = [];

        public bool HasErrors { get; private set; }

        public void AddArgument(string name, IInputType type, string fieldSelectionMap)
        {
            var argument = new MutableInputFieldDefinition(name, type);

            argument.Directives.Add(
                new Directive(
                    requireDefinition,
                    new ArgumentAssignment("field", fieldSelectionMap)));

            Arguments.Add(argument);
        }

        /// <summary>
        /// Claims <paramref name="name"/> for the selection identified by <paramref name="key"/>.
        /// Returns <c>false</c> when the name is already claimed, and reports an error when the
        /// earlier claim came from a different selection.
        /// </summary>
        public bool Claim(Dictionary<string, string> claimed, string name, string key)
        {
            if (claimed.TryGetValue(name, out var existingKey))
            {
                if (!existingKey.Equals(key, StringComparison.Ordinal))
                {
                    Report(TransformRequiresToRequire_DuplicateField, name);
                }

                return false;
            }

            claimed.Add(name, key);
            return true;
        }

        public void Report(string format, params object[] args)
        {
            HasErrors = true;

            log.Write(
                LogEntryBuilder.New()
                    .SetMessage(format, [TargetField.Coordinate.ToString(), Schema.Name, .. args])
                    .SetCode(LogEntryCodes.FederationRequiresInvalid)
                    .SetSeverity(LogSeverity.Error)
                    .SetCoordinate(TargetField.Coordinate)
                    .SetSchema(Schema)
                    .Build());
        }
    }
}
