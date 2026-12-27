using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Text;
using HotChocolate.Fusion.ApolloFederation;
using HotChocolate.Fusion.Connectors;
using HotChocolate.Fusion.Definitions;
using HotChocolate.Fusion.DirectiveMergers;
using HotChocolate.Fusion.Directives;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Info;
using HotChocolate.Fusion.Language;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.Results;
using HotChocolate.Fusion.Rewriters;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Fusion.SchemaVisitors;
using HotChocolate.Fusion.SyntaxRewriters;
using HotChocolate.Language;
using HotChocolate.Language.Utilities;
using HotChocolate.Language.Visitors;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.StringUtilities;
using ArgumentNames = HotChocolate.Fusion.WellKnownArgumentNames;
using DirectiveNames = HotChocolate.Fusion.WellKnownDirectiveNames;
using FieldNames = HotChocolate.Fusion.WellKnownFieldNames;
using TypeNames = HotChocolate.Fusion.WellKnownTypeNames;
using StringValueNode = HotChocolate.Language.StringValueNode;
using NullValueNode = HotChocolate.Language.NullValueNode;
using EnumValueNode = HotChocolate.Language.EnumValueNode;
using ListValueNode = HotChocolate.Language.ListValueNode;
using IValueNode = HotChocolate.Language.IValueNode;
using IntValueNode = HotChocolate.Language.IntValueNode;
using BooleanValueNode = HotChocolate.Language.BooleanValueNode;

namespace HotChocolate.Fusion;

internal sealed partial class SourceSchemaMerger
{
    private static readonly FusionFieldDefinitionSyntaxRewriter s_fieldDefinitionRewriter = new();

    private static readonly DirectiveDefinitionNode s_costCanonicalDefinitionNode =
        new CostMutableDirectiveDefinition(BuiltIns.String.Create()).ToSyntaxNode();

    private static readonly DirectiveDefinitionNode s_listSizeCanonicalDefinitionNode =
        new ListSizeMutableDirectiveDefinition(
            BuiltIns.Int.Create(), BuiltIns.String.Create(), BuiltIns.Boolean.Create()).ToSyntaxNode();

    private readonly ImmutableSortedSet<MutableSchemaDefinition> _schemas;
    private readonly FrozenDictionary<string, string> _schemaConstantNames;
    private readonly SourceSchemaMergerOptions _options;
    private readonly ShareableFieldRuntimeTypeRouting _shareableFieldRuntimeTypeRouting;
    private readonly RouterContextDefinition? _routerContext;
    private readonly bool _hasConnectors;
    private readonly FrozenDictionary<string, ITypeDefinition> _fusionTypeDefinitions;
    private readonly FrozenDictionary<string, MutableDirectiveDefinition>
        _fusionDirectiveDefinitions;
    private readonly Dictionary<string, ValueSelectionToSelectionSetRewriter>
        _selectedValueToSelectionSetRewriters = [];
    private readonly Dictionary<MutableSchemaDefinition, bool> _costDefinitionCompatibility = [];
    private readonly Dictionary<MutableSchemaDefinition, bool> _listSizeDefinitionCompatibility = [];
    private readonly FrozenDictionary<string, IDirectiveMerger> _directiveMergers;
    private readonly List<Action> _applyDirectiveActions = [];

    public SourceSchemaMerger(
        ImmutableSortedSet<MutableSchemaDefinition> schemas,
        SourceSchemaMergerOptions? options = null)
        : this(schemas, options, ShareableFieldRuntimeTypeRouting.SourceLocal)
    {
    }

    public SourceSchemaMerger(
        ImmutableSortedSet<MutableSchemaDefinition> schemas,
        SourceSchemaMergerOptions? options,
        ShareableFieldRuntimeTypeRouting shareableFieldRuntimeTypeRouting)
        : this(schemas, options, shareableFieldRuntimeTypeRouting, null)
    {
    }

    public SourceSchemaMerger(
        ImmutableSortedSet<MutableSchemaDefinition> schemas,
        SourceSchemaMergerOptions? options,
        ShareableFieldRuntimeTypeRouting shareableFieldRuntimeTypeRouting,
        RouterContextDefinition? routerContext)
    {
        _schemas = schemas;
        _schemaConstantNames = schemas.ToFrozenDictionary(s => s.Name, s => ToConstantCase(s.Name));
        _options = options ?? new SourceSchemaMergerOptions();
        _shareableFieldRuntimeTypeRouting = shareableFieldRuntimeTypeRouting;
        _routerContext = routerContext is { IsUsed: true } && _options.AddFusionDefinitions
            ? routerContext
            : null;
        _hasConnectors = schemas.Any(static s => s.Features.Get<ConnectorOriginMetadata>() is not null);
        _fusionTypeDefinitions = CreateFusionTypeDefinitions();
        _fusionDirectiveDefinitions = CreateFusionDirectiveDefinitions();
        _directiveMergers =
            new Dictionary<string, IDirectiveMerger>
            {
                {
                    DirectiveNames.FusionPolicy,
                    new PolicyDirectiveMerger(
                        _fusionDirectiveDefinitions[DirectiveNames.FusionPolicy])
                },
                {
                    DirectiveNames.CacheControl,
                    new CacheControlDirectiveMerger(_options.CacheControlMergeBehavior)
                },
                {
                    DirectiveNames.McpToolAnnotations,
                    new McpToolAnnotationsDirectiveMerger(DirectiveMergeBehavior.Include)
                },
                {
                    DirectiveNames.OneOf,
                    new OneOfDirectiveMerger(DirectiveMergeBehavior.Include)
                },
                {
                    DirectiveNames.OptInFeatureStability,
                    new OptInFeatureStabilityDirectiveMerger(DirectiveMergeBehavior.Include)
                },
                {
                    DirectiveNames.RequiresOptIn,
                    new RequiresOptInDirectiveMerger(DirectiveMergeBehavior.Include)
                },
                {
                    DirectiveNames.SerializeAs,
                    new SerializeAsDirectiveMerger(DirectiveMergeBehavior.Include)
                },
                {
                    DirectiveNames.SpecifiedBy,
                    new SpecifiedByDirectiveMerger(DirectiveMergeBehavior.Include)
                },
                {
                    DirectiveNames.Tag,
                    new TagDirectiveMerger(_options.TagMergeBehavior)
                }
            }.ToFrozenDictionary();
    }

    public CompositionResult<MutableSchemaDefinition> Merge()
    {
        var mergedSchema = new MutableSchemaDefinition();

        ApplyStandInOverrides();
        MergeTypes(mergedSchema);
        MergeDirectiveDefinitions(mergedSchema);
        ApplyDirectives();
        ApplyImplementsClosure(mergedSchema);
        ProjectInterfaceObjectFields(mergedSchema);
        SetOperationTypes(mergedSchema);
        AddFusionLookupDirectives(mergedSchema);
        AddFusionHttpSourceDirectives(mergedSchema);
        AddNodeField(mergedSchema);
        PolicyInheritance.Apply(
            mergedSchema,
            _fusionDirectiveDefinitions[DirectiveNames.FusionPolicy],
            _schemas);

        // Merge directives.
        var memberDefinitions = _schemas.Select(s => new DirectivesProviderInfo(s, s)).ToImmutableArray();
        _directiveMergers[DirectiveNames.Tag].MergeDirectives(mergedSchema, memberDefinitions, mergedSchema);
        _directiveMergers[DirectiveNames.OptInFeatureStability]
            .MergeDirectives(mergedSchema, memberDefinitions, mergedSchema);

        // Remove unreferenced definitions.
        if (_options.RemoveUnreferencedDefinitions)
        {
            mergedSchema.RemoveUnreferencedDefinitions(
                MutableSchemaDefinitionExtensions.GetPreservedTypeNames(_schemas),
                MutableSchemaDefinitionExtensions.GetPreservedDirectiveNames(_schemas),
                seedUnionsAsRoots: false);
        }

        // Add Fusion definitions.
        if (_options.AddFusionDefinitions)
        {
            AddFusionDefinitions(mergedSchema);
            LiftConnectorKindOntoSchemaMetadata(mergedSchema);
            AddFusionRouterContext(mergedSchema);
        }

        return mergedSchema;
    }

    private void MergeTypes(MutableSchemaDefinition mergedSchema)
    {
        // [TypeName: [{Type, Schema}, ...], ...].
        var typeGroupByName = _schemas
            .SelectMany(s => s.Types, (schema, type) => new TypeInfo(type, schema))
            .GroupBy(i => i.Type.Name);

        foreach (var (_, typeGroup) in typeGroupByName)
        {
            var typeGroupArr = typeGroup.ToImmutableArray();

            // An @interfaceObject stand-in is merged into the interface of the same name and never
            // appears in the composed schema, so it is excluded from the group before the kind is
            // determined. Its contributed fields are projected onto the interface and its
            // implementing types by ProjectInterfaceObjectFields. When every declaration of the name
            // is a stand-in, INTERFACE_OBJECT_NO_INTERFACE has already failed pre-merge.
            // The built-in connector types are source schema definitions and are never merged.
            var consideredTypes = typeGroupArr
                .Where(
                    i => !IsInterfaceObjectStandIn(i.Type)
                        && !FusionBuiltIns.IsBuiltInConnectorType(i.Type))
                .ToImmutableArray();

            if (consideredTypes.Length == 0)
            {
                continue;
            }

            var kind = consideredTypes[0].Type.Kind;

            Assert(consideredTypes.All(i => i.Type.Kind == kind));

            // ReSharper disable once SwitchExpressionHandlesSomeKnownEnumValuesWithExceptionInDefault
            ITypeDefinition? mergedType = kind switch
            {
                TypeKind.Enum => MergeEnumTypes(consideredTypes, mergedSchema),
                TypeKind.InputObject => MergeInputTypes(consideredTypes, mergedSchema),
                // The full group (including @interfaceObject stand-ins) is merged into the
                // interface, so each stand-in's contract fields flow through the ordinary output
                // field merge and are attributed to their source schema.
                TypeKind.Interface => MergeInterfaceTypes(typeGroupArr, mergedSchema),
                TypeKind.Object => MergeObjectTypes(consideredTypes, mergedSchema),
                TypeKind.Scalar => MergeScalarTypes(consideredTypes, mergedSchema),
                TypeKind.Union => MergeUnionTypes(consideredTypes, mergedSchema),
                _ => throw new InvalidOperationException()
            };

            if (mergedType is not null)
            {
                mergedSchema.Types.Add(mergedType);
            }
        }
    }

    private void MergeDirectiveDefinitions(MutableSchemaDefinition mergedSchema)
    {
        // [DirectiveName: [{DirectiveDefinition, Schema}, ...], ...].
        var directiveDefinitionGroupByName = _schemas
            .SelectMany(
                s => s.DirectiveDefinitions.AsEnumerable(),
                (schema, directiveDefinition) => new DirectiveDefinitionInfo(directiveDefinition, schema))
            .GroupBy(i => i.DirectiveDefinition.Name);

        foreach (var grouping in directiveDefinitionGroupByName)
        {
            if (!_directiveMergers.TryGetValue(grouping.Key, out var directiveMerger))
            {
                MergeExecutableDirectiveDefinition([.. grouping], mergedSchema);
                continue;
            }

            if (directiveMerger.MergeBehavior is DirectiveMergeBehavior.Ignore)
            {
                continue;
            }

            var canonicalDirectiveDefinition = directiveMerger.GetCanonicalDirectiveDefinition(mergedSchema);
            var canonicalDirectiveNode = canonicalDirectiveDefinition.ToSyntaxNode();

            // Ensure that all directive definitions are compatible with the canonical definition.
            if (!grouping.All(
                d => DirectiveDefinitionCompatibility.IsSourceCompatibleWithCanonical(
                    d.DirectiveDefinition.ToSyntaxNode(),
                    canonicalDirectiveNode)))
            {
                // Skip merging if there is a mismatch.
                continue;
            }

            directiveMerger.MergeDirectiveDefinition(canonicalDirectiveDefinition, mergedSchema);
        }
    }

    private void ApplyDirectives()
    {
        foreach (var action in _applyDirectiveActions)
        {
            action.Invoke();
        }
    }

    private void AddFusionLookupDirectives(MutableSchemaDefinition mergedSchema)
    {
        foreach (var schema in _schemas)
        {
            var discoverLookups = new DiscoverLookupsSchemaVisitor(schema);

            // [TypeName: [{LookupField, Path, Schema}, ...], ...].
            var lookupFieldGroupByTypeName = discoverLookups.Discover();

            foreach (var (typeName, lookupFieldGroup) in lookupFieldGroupByTypeName)
            {
                if (!mergedSchema.Types.TryGetType<IMutableTypeDefinition>(
                    typeName,
                    out var mergedType))
                {
                    continue;
                }

                foreach (var (sourceField, sourcePath, sourceSchema) in lookupFieldGroup)
                {
                    var schemaArgument = new EnumValueNode(_schemaConstantNames[sourceSchema.Name]);

                    var fieldArgument =
                        s_fieldDefinitionRewriter
                            .Rewrite(sourceField.ToSyntaxNode())!
                            .ToString(indented: false);

                    IValueNode pathArgument = sourcePath is null
                        ? NullValueNode.Default
                        : new StringValueNode(sourcePath);

                    var @internal = sourceField.IsInternal;

                    if (@internal)
                    {
                        AddFusionConnectorLookupDirectives(mergedType, sourceField, sourceSchema);
                    }

                    foreach (var valueSelectionGroup in sourceField.GetValueSelectionGroups())
                    {
                        var keyArgument = sourceField.GetKeyFields(valueSelectionGroup, sourceSchema);

                        var mapArgument =
                            new ListValueNode(
                                valueSelectionGroup.ConvertAll(
                                    a => new StringValueNode(a.ToString(indented: false))));

                        mergedType.Directives.Add(
                            new Directive(
                                _fusionDirectiveDefinitions[DirectiveNames.FusionLookup],
                                new ArgumentAssignment(ArgumentNames.Schema, schemaArgument),
                                new ArgumentAssignment(ArgumentNames.Key, keyArgument),
                                new ArgumentAssignment(ArgumentNames.Field, fieldArgument),
                                new ArgumentAssignment(ArgumentNames.Map, mapArgument),
                                new ArgumentAssignment(ArgumentNames.Path, pathArgument),
                                new ArgumentAssignment(ArgumentNames.Internal, @internal)));
                    }
                }
            }
        }
    }

    // The canonical node field belongs to the gateway, so @inaccessible on a source schema's node
    // field does not hide it when global object identification is enabled.
    private void AddNodeField(MutableSchemaDefinition mergedSchema)
    {
        if (_options.EnableGlobalObjectIdentification
            && mergedSchema.Types.TryGetType<IInterfaceTypeDefinition>(TypeNames.Node, out var nodeType)
            && mergedSchema.Types.TryGetType<IScalarTypeDefinition>(TypeNames.ID, out var idType)
            && mergedSchema.QueryType is { } queryType)
        {
            Directive? nodeFieldPolicy = null;

            if (queryType.Fields.TryGetField(FieldNames.Node, out var nodeField)
                && IsGoiNodeField(nodeField, nodeType, idType))
            {
                nodeFieldPolicy = nodeField.Directives.FirstOrDefault(DirectiveNames.FusionPolicy);
                queryType.Fields.Remove(nodeField);
            }

            // Only remove the GOI-shaped nodes field; user-defined nodes fields remain visible.
            if (queryType.Fields.TryGetField(FieldNames.Nodes, out var nodesField)
                && IsGoiNodesField(nodesField, nodeType, idType))
            {
                queryType.Fields.Remove(nodesField);
            }

            if (!queryType.Fields.ContainsName(FieldNames.Node))
            {
                var canonicalNodeField = new MutableOutputFieldDefinition(FieldNames.Node, nodeType);
                canonicalNodeField.Arguments.Add(
                    new MutableInputFieldDefinition(ArgumentNames.Id, new NonNullType(idType)));

                if (nodeFieldPolicy is not null)
                {
                    canonicalNodeField.Directives.Add(nodeFieldPolicy);
                }

                canonicalNodeField.Directives.Add(
                    new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionGatewayField]));

                queryType.Fields.Add(canonicalNodeField);
            }
        }
    }

    private static bool IsGoiNodeField(
        MutableOutputFieldDefinition field,
        IInterfaceTypeDefinition nodeType,
        IScalarTypeDefinition idType)
    {
        if (field.Name != FieldNames.Node
            || field.Type != nodeType
            || field.Arguments.Count != 1
            || !field.Arguments.TryGetField(ArgumentNames.Id, out var argument))
        {
            return false;
        }

        return argument.Type is NonNullType { NullableType: var nullableType }
            && nullableType.NamedType() == idType
            && nullableType.Kind == TypeKind.Scalar;
    }

    private static bool IsGoiNodesField(
        MutableOutputFieldDefinition field,
        IInterfaceTypeDefinition nodeType,
        IScalarTypeDefinition idType)
    {
        if (field.Name != FieldNames.Nodes
            || field.Type.NamedType() != nodeType
            || field.Arguments.Count != 1
            || !field.Arguments.TryGetField(ArgumentNames.Ids, out var argument))
        {
            return false;
        }

        return argument.Type is NonNullType
        {
            NullableType: ListType
            {
                ElementType: NonNullType
                {
                    NullableType: var idElementType
                }
            }
        }
            && idElementType.NamedType() == idType
            && idElementType.Kind == TypeKind.Scalar;
    }

    /// <summary>
    /// Takes two arguments with the same name but possibly differing in type, description, or
    /// default value, and returns a single, unified argument definition.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Arguments">
    /// Specification
    /// </seealso>
    private static MutableInputFieldDefinition MergeArguments(
        MutableInputFieldDefinition argumentA,
        MutableInputFieldDefinition argumentB)
    {
        var typeA = argumentA.Type;
        var typeB = argumentB.Type;
        var type = MostRestrictiveType(typeA, typeB);
        var description = argumentA.Description ?? argumentB.Description;
        var defaultValue = argumentA.DefaultValue ?? argumentB.DefaultValue;
        var deprecationReason = argumentA.DeprecationReason ?? argumentB.DeprecationReason;

        return new MutableInputFieldDefinition(argumentA.Name, type.ExpectInputType())
        {
            DefaultValue = defaultValue,
            Description = description,
            DeprecationReason = deprecationReason
        };
    }

    /// <summary>
    /// Merges multiple arguments that share the same name across different field definitions into a
    /// single composed argument definition.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Argument-Definitions">
    /// Specification
    /// </seealso>
    private MutableInputFieldDefinition? MergeArgumentDefinitions(
        ImmutableArray<FieldArgumentInfo> argumentGroup,
        MutableSchemaDefinition mergedSchema)
    {
        Assert(!argumentGroup.Any(i => i.Argument.HasRequireDirective));

        var mergedArgument = argumentGroup.Select(i => i.Argument).FirstOrDefault();

        if (mergedArgument is null)
        {
            return null;
        }

        foreach (var argumentInfo in argumentGroup)
        {
            mergedArgument = MergeArguments(mergedArgument, argumentInfo.Argument);
        }

        mergedArgument.Type = mergedArgument.Type
            .ReplaceNamedType(_ => GetOrCreateType(mergedSchema, mergedArgument.Type))
            .ExpectInputType();

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    argumentGroup.Select(g => new DirectivesProviderInfo(g.Argument, g.Schema)).ToImmutableArray();
                DeriveCostDirectives(
                    mergedArgument,
                    memberDefinitions,
                    mergedSchema,
                    CostCoordinateKind.InputValue,
                    mergedArgument.Type);
                _directiveMergers[DirectiveNames.RequiresOptIn]
                    .MergeDirectives(mergedArgument, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag].MergeDirectives(mergedArgument, memberDefinitions, mergedSchema);

                AddFusionCostDirectives(mergedArgument, memberDefinitions);
                AddFusionInputFieldDirectives(mergedArgument, argumentGroup);

                if (argumentGroup.Any(i => i.Argument.HasInaccessibleDirective()))
                {
                    mergedArgument.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        return mergedArgument;
    }

    /// <summary>
    /// Consolidates multiple enum definitions (all sharing the <i>same name</i>) into one final
    /// enum type.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Enum-Types">
    /// Specification
    /// </seealso>
    private MutableEnumTypeDefinition MergeEnumTypes(
        ImmutableArray<TypeInfo> typeGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstEnum = typeGroup[0].Type;
        var typeName = firstEnum.Name;
        var description = firstEnum.Description;
        var enumType = GetOrCreateType<MutableEnumTypeDefinition>(mergedSchema, typeName);

        for (var i = 1; i < typeGroup.Length; i++)
        {
            description ??= typeGroup[i].Type.Description;
        }

        enumType.Description = description;

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    typeGroup.Select(g => new DirectivesProviderInfo(g.Type, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.FusionPolicy]
                    .MergeDirectives(enumType, memberDefinitions, mergedSchema);
                DeriveCostDirectives(enumType, memberDefinitions, mergedSchema, CostCoordinateKind.LeafType, null);
                _directiveMergers[DirectiveNames.Tag].MergeDirectives(enumType, memberDefinitions, mergedSchema);

                AddFusionCostDirectives(enumType, memberDefinitions);
                AddFusionTypeDirectives(enumType, typeGroup);

                if (typeGroup.Any(i => i.Type.HasInaccessibleDirective()))
                {
                    enumType.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        // [EnumValueName: [{EnumValue, EnumType, Schema}, ...], ...].
        var enumValueGroupByName = typeGroup
            .SelectMany(
                i => ((MutableEnumTypeDefinition)i.Type).Values.AsEnumerable(),
                (i, v) => new EnumValueInfo(v, (MutableEnumTypeDefinition)i.Type, i.Schema))
            .GroupBy(i => i.EnumValue.Name);

        foreach (var enumValueGroup in enumValueGroupByName)
        {
            enumType.Values.Add(MergeEnumValues([.. enumValueGroup], mergedSchema));
        }

        return enumType;
    }

    /// <summary>
    /// Merges multiple enum value definitions, all sharing the same name, into a single composed
    /// enum value. This ensures the final enum value in a composed schema maintains a consistent
    /// description.
    /// </summary>
    private MutableEnumValue MergeEnumValues(
        ImmutableArray<EnumValueInfo> enumValueGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstValue = enumValueGroup[0].EnumValue;
        var valueName = firstValue.Name;
        var description = firstValue.Description;
        var deprecationReason = firstValue.DeprecationReason;

        for (var i = 1; i < enumValueGroup.Length; i++)
        {
            var enumValueInfo = enumValueGroup[i];
            description ??= enumValueInfo.EnumValue.Description;
            deprecationReason ??= enumValueInfo.EnumValue.DeprecationReason;
        }

        var enumValue = new MutableEnumValue(valueName)
        {
            Description = description,
            DeprecationReason = deprecationReason
        };

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    enumValueGroup.Select(g => new DirectivesProviderInfo(g.EnumValue, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.RequiresOptIn]
                    .MergeDirectives(enumValue, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag].MergeDirectives(enumValue, memberDefinitions, mergedSchema);

                AddFusionEnumValueDirectives(enumValue, enumValueGroup);

                if (enumValueGroup.Any(i => i.EnumValue.HasInaccessibleDirective()))
                {
                    enumValue.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        return enumValue;
    }

    /// <summary>
    /// Produces a single input type definition by unifying multiple input types that share the
    /// <i>same name</i>. Each of these input types may come from different sources, yet must align
    /// into one coherent definition.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Input-Types">
    /// Specification
    /// </seealso>
    private MutableInputObjectTypeDefinition MergeInputTypes(
        ImmutableArray<TypeInfo> typeGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstType = (MutableInputObjectTypeDefinition)typeGroup[0].Type;
        var typeName = firstType.Name;
        var description = firstType.Description;
        var inputObjectType =
            GetOrCreateType<MutableInputObjectTypeDefinition>(mergedSchema, typeName);

        for (var i = 1; i < typeGroup.Length; i++)
        {
            description ??= typeGroup[i].Type.Description;
        }

        inputObjectType.Description = description;

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    typeGroup.Select(g => new DirectivesProviderInfo(g.Type, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.OneOf]
                    .MergeDirectives(inputObjectType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag]
                    .MergeDirectives(inputObjectType, memberDefinitions, mergedSchema);

                AddFusionTypeDirectives(inputObjectType, typeGroup);

                if (typeGroup.Any(i => i.Type.HasInaccessibleDirective()))
                {
                    inputObjectType.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        // [FieldName: [{Field, Type, Schema}, ...], ...].
        var fieldGroupByName = typeGroup
            .SelectMany(
                i => ((MutableInputObjectTypeDefinition)i.Type).Fields.AsEnumerable(),
                (i, f) => new InputFieldInfo(f, (MutableInputObjectTypeDefinition)i.Type, i.Schema))
            .GroupBy(i => i.Field.Name)
            // Intersection: Field definition count matches type definition count.
            .Where(g => g.Count() == typeGroup.Length);

        foreach (var fieldGroup in fieldGroupByName)
        {
            var mergedField = MergeInputFields([.. fieldGroup], mergedSchema);
            inputObjectType.Fields.Add(mergedField);
        }

        return inputObjectType;
    }

    /// <summary>
    /// Merges multiple input field definitions, all sharing the same field name, into a single
    /// composed input field. This ensures the final input type in a composed schema maintains a
    /// consistent type, description, and default value for that field.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Input-Fields">
    /// Specification
    /// </seealso>
    private MutableInputFieldDefinition MergeInputFields(
        ImmutableArray<InputFieldInfo> inputFieldGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstField = inputFieldGroup[0].Field;
        var fieldName = firstField.Name;
        var fieldType = firstField.Type;
        var description = firstField.Description;
        var defaultValue = firstField.DefaultValue;
        var deprecationReason = firstField.DeprecationReason;

        for (var i = 1; i < inputFieldGroup.Length; i++)
        {
            var inputFieldInfo = inputFieldGroup[i];
            fieldType = MostRestrictiveType(fieldType, inputFieldInfo.Field.Type).ExpectInputType();
            description ??= inputFieldInfo.Field.Description;
            defaultValue ??= inputFieldInfo.Field.DefaultValue;
            deprecationReason ??= inputFieldInfo.Field.DeprecationReason;
        }

        var inputField = new MutableInputFieldDefinition(fieldName)
        {
            DefaultValue = defaultValue,
            Description = description,
            DeprecationReason = deprecationReason,
            Type = fieldType
                .ReplaceNamedType(_ => GetOrCreateType(mergedSchema, fieldType))
                .ExpectInputType()
        };

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    inputFieldGroup.Select(g => new DirectivesProviderInfo(g.Field, g.Schema)).ToImmutableArray();
                DeriveCostDirectives(
                    inputField, memberDefinitions, mergedSchema, CostCoordinateKind.InputValue, inputField.Type);
                _directiveMergers[DirectiveNames.RequiresOptIn]
                    .MergeDirectives(inputField, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag].MergeDirectives(inputField, memberDefinitions, mergedSchema);

                AddFusionCostDirectives(inputField, memberDefinitions);
                AddFusionInputFieldDirectives(inputField, inputFieldGroup);

                if (inputFieldGroup.Any(i => i.Field.HasInaccessibleDirective()))
                {
                    inputField.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        return inputField;
    }

    /// <summary>
    /// Unifies multiple interface definitions (all sharing the same name) into a single composed
    /// interface type.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Interface-Types">
    /// Specification
    /// </seealso>
    private MutableInterfaceTypeDefinition MergeInterfaceTypes(
        ImmutableArray<TypeInfo> typeGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstType = typeGroup[0].Type;
        var typeName = firstType.Name;
        var description = firstType.Description;
        var interfaceType = GetOrCreateType<MutableInterfaceTypeDefinition>(mergedSchema, typeName);

        for (var i = 1; i < typeGroup.Length; i++)
        {
            description ??= typeGroup[i].Type.Description;
        }

        interfaceType.Description = description;

        // [InterfaceName: [{InterfaceType, Schema}, ...], ...]. The group may include
        // @interfaceObject stand-ins, which are object types, so implements edges are read from the
        // common complex-type base rather than the interface type.
        var interfaceGroupByName = typeGroup
            .SelectMany(
                i => ((MutableComplexTypeDefinition)i.Type).Implements.AsEnumerable(),
                (i, it) => new InterfaceInfo(it, i.Schema))
            .GroupBy(i => i.InterfaceType.Name)
            .Where(g => !g.Any(i => i.InterfaceType.HasInaccessibleDirective()))
            .ToArray();

        foreach (var (interfaceName, _) in interfaceGroupByName)
        {
            interfaceType.Implements.Add(
                GetOrCreateType<MutableInterfaceTypeDefinition>(mergedSchema, interfaceName));
        }

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    typeGroup.Select(g => new DirectivesProviderInfo(g.Type, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.FusionPolicy]
                    .MergeDirectives(interfaceType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.CacheControl].MergeDirectives(interfaceType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag].MergeDirectives(interfaceType, memberDefinitions, mergedSchema);

                AddFusionTypeDirectives(interfaceType, typeGroup);
                AddFusionInterfaceObjectDirectives(interfaceType, typeGroup);
                AddFusionContextDirectives(interfaceType, typeGroup);
                AddFusionImplementsDirectives(interfaceType, [.. interfaceGroupByName.SelectMany(g => g)]);

                if (typeGroup.Any(i => i.Type.HasInaccessibleDirective()))
                {
                    interfaceType.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        // [FieldName: [{Field, Type, Schema}, ...], ...]. Stand-in contract fields are merged in
        // alongside the interface-declared fields via the ordinary output field merge.
        var fieldGroupByName = typeGroup
            .SelectMany(
                i => ((MutableComplexTypeDefinition)i.Type).Fields.AsEnumerable(),
                (i, f) => new OutputFieldInfo(f, (MutableComplexTypeDefinition)i.Type, i.Schema))
            .GroupBy(i => i.Field.Name)
            .ToImmutableArray();

        foreach (var fieldGroup in fieldGroupByName)
        {
            var mergedField = MergeOutputFields([.. fieldGroup], interfaceType, mergedSchema);

            if (mergedField is not null)
            {
                interfaceType.Fields.Add(mergedField);
            }
        }

        return interfaceType;
    }

    /// <summary>
    /// Combines multiple object type definitions (all sharing the <i>same name</i>) into a single
    /// composed type. It processes each candidate type, discarding any that are internal, and then
    /// unifies their descriptions, deprecation state, and fields.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Object-Types">
    /// Specification
    /// </seealso>
    private MutableObjectTypeDefinition? MergeObjectTypes(
        ImmutableArray<TypeInfo> typeGroup,
        MutableSchemaDefinition mergedSchema)
    {
        // Filter out internal types.
        typeGroup = [.. typeGroup.Where(i => !((MutableObjectTypeDefinition)i.Type).IsInternal)];

        if (typeGroup.Length == 0)
        {
            return null;
        }

        var firstType = (MutableObjectTypeDefinition)typeGroup[0].Type;
        var typeName = firstType.Name;
        var description = firstType.Description;
        var deprecationReason = firstType.DeprecationReason;
        var objectType = GetOrCreateType<MutableObjectTypeDefinition>(mergedSchema, typeName);

        for (var i = 1; i < typeGroup.Length; i++)
        {
            var currentType = (MutableObjectTypeDefinition)typeGroup[i].Type;
            description ??= currentType.Description;
            deprecationReason ??= currentType.DeprecationReason;
        }

        objectType.Description = description;
        objectType.DeprecationReason = deprecationReason;

        // [InterfaceName: [{InterfaceType, Schema}, ...], ...].
        var interfaceGroupByName = typeGroup
            .SelectMany(
                i => ((MutableObjectTypeDefinition)i.Type).Implements.AsEnumerable(),
                (i, it) => new InterfaceInfo(it, i.Schema))
            .GroupBy(i => i.InterfaceType.Name)
            .Where(g => !g.Any(i => i.InterfaceType.HasInaccessibleDirective()))
            .ToArray();

        foreach (var (interfaceName, _) in interfaceGroupByName)
        {
            objectType.Implements.Add(
                GetOrCreateType<MutableInterfaceTypeDefinition>(mergedSchema, interfaceName));
        }

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions = typeGroup.Select(g => new DirectivesProviderInfo(g.Type, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.FusionPolicy]
                    .MergeDirectives(objectType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.CacheControl]
                    .MergeDirectives(objectType, memberDefinitions, mergedSchema);
                DeriveCostDirectives(
                    objectType, memberDefinitions, mergedSchema, CostCoordinateKind.CompositeType, null);
                _directiveMergers[DirectiveNames.Tag]
                    .MergeDirectives(objectType, memberDefinitions, mergedSchema);

                AddFusionCostDirectives(objectType, memberDefinitions);
                AddFusionTypeDirectives(objectType, typeGroup);
                AddFusionContextDirectives(objectType, typeGroup);
                AddFusionImplementsDirectives(objectType, [.. interfaceGroupByName.SelectMany(g => g)]);

                if (typeGroup.Any(i => i.Type.HasInaccessibleDirective()))
                {
                    objectType.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        // [FieldName: [{Field, Type, Schema}, ...], ...].
        var fieldGroupByName = typeGroup
            .SelectMany(
                i => ((MutableObjectTypeDefinition)i.Type).Fields.AsEnumerable(),
                (i, f) => new OutputFieldInfo(f, (MutableComplexTypeDefinition)i.Type, i.Schema))
            .GroupBy(i => i.Field.Name)
            .ToImmutableArray();

        foreach (var fieldGroup in fieldGroupByName)
        {
            var mergedField = MergeOutputFields([.. fieldGroup], objectType, mergedSchema);

            if (mergedField is not null)
            {
                objectType.Fields.Add(mergedField);
            }
        }

        return objectType;
    }

    /// <summary>
    /// Used when multiple fields across different object or interface types share the same field
    /// name and must be merged into a single composed field. This algorithm ensures that the final
    /// composed schema has one definitive definition for that field, resolving differences in type,
    /// description, and arguments.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Output-Fields">
    /// Specification
    /// </seealso>
    private MutableOutputFieldDefinition? MergeOutputFields(
        ImmutableArray<OutputFieldInfo> fieldGroup,
        MutableComplexTypeDefinition complexType,
        MutableSchemaDefinition mergedSchema)
    {
        // Filter out internal or overridden fields.
        fieldGroup =
            [.. fieldGroup.Where(i => i.Field is { IsInternal: false, IsOverridden: false })];

        if (fieldGroup.Length == 0)
        {
            return null;
        }

        var firstField = fieldGroup[0].Field;
        var fieldName = firstField.Name;
        var description = firstField.Description;
        var deprecationReason = firstField.DeprecationReason;

        // The return type is computed from all field types together so that the result is
        // independent of source schema order. Pre-merge validation has already asserted that a
        // least restrictive type exists.
        var fieldTypes = new (IType Type, MutableSchemaDefinition Schema)[fieldGroup.Length];

        for (var i = 0; i < fieldGroup.Length; i++)
        {
            fieldTypes[i] = (fieldGroup[i].Field.Type, fieldGroup[i].Schema);
        }

        var hasLeastRestrictiveType =
            TypeMergeHelper.TryGetLeastRestrictiveType(fieldTypes, out var leastRestrictiveType);
        Assert(hasLeastRestrictiveType);
        var fieldType = leastRestrictiveType!.ExpectOutputType();

        for (var i = 1; i < fieldGroup.Length; i++)
        {
            var fieldInfo = fieldGroup[i];
            description ??= fieldInfo.Field.Description;
            deprecationReason ??= fieldInfo.Field.DeprecationReason;
        }

        var outputField = new MutableOutputFieldDefinition(fieldName)
        {
            Description = description,
            DeprecationReason = deprecationReason,
            Type = fieldType
                .ReplaceNamedType(_ => GetOrCreateType(mergedSchema, fieldType))
                .ExpectOutputType()
        };

        // [ArgumentName: [{Argument, Field, Type, Schema}, ...], ...].
        var argumentGroupByName = fieldGroup
            .SelectMany(
                i => i.Field.Arguments.AsEnumerable(),
                (i, a) => new FieldArgumentInfo(a, i.Field, i.Type, i.Schema))
            .Where(i => !i.Argument.HasRequireDirective)
            .GroupBy(i => i.Argument.Name)
            // Intersection: Argument definition count matches field definition count.
            .Where(g => g.Count() == fieldGroup.Length);

        foreach (var argumentGroup in argumentGroupByName)
        {
            var mergedArgument = MergeArgumentDefinitions([.. argumentGroup], mergedSchema);

            if (mergedArgument is not null)
            {
                outputField.Arguments.Add(mergedArgument);
            }
        }

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    fieldGroup.Select(g => new DirectivesProviderInfo(g.Field, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.FusionPolicy]
                    .MergeDirectives(outputField, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.CacheControl]
                    .MergeDirectives(outputField, memberDefinitions, mergedSchema);
                DeriveCostDirectives(
                    outputField, memberDefinitions, mergedSchema, CostCoordinateKind.OutputField, outputField.Type);
                DeriveListSizeDirectives(outputField, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.McpToolAnnotations]
                    .MergeDirectives(outputField, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.RequiresOptIn]
                    .MergeDirectives(outputField, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag]
                    .MergeDirectives(outputField, memberDefinitions, mergedSchema);

                AddFusionCostDirectives(outputField, memberDefinitions);
                AddFusionFieldDirectives(outputField, fieldGroup);
                AddFusionConnectorDirectives(outputField, fieldGroup);
                AddFusionListSizeDirectives(outputField, memberDefinitions);
                AddFusionRequiresDirectives(outputField, complexType, [.. fieldGroup]);
                AddFusionEventStreamDirectives(outputField, fieldGroup);

                if (fieldGroup.Any(i => i.Field.HasInaccessibleDirective()))
                {
                    outputField.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        return outputField;
    }

    /// <summary>
    /// Merges multiple scalar definitions that share the same name into a single scalar type. It
    /// unifies descriptions so that the final type retains the first available non-<c>null</c>
    /// description.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Scalar-Types">
    /// Specification
    /// </seealso>
    private MutableScalarTypeDefinition? MergeScalarTypes(
        ImmutableArray<TypeInfo> typeGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstScalar = typeGroup[0].Type;
        var typeName = firstScalar.Name;

        // Built-in Fusion scalar types should not be merged.
        if (FusionBuiltIns.IsBuiltInSourceSchemaScalar(typeName))
        {
            return null;
        }

        var description = firstScalar.Description;
        var scalarType = GetOrCreateType<MutableScalarTypeDefinition>(mergedSchema, typeName);

        for (var i = 1; i < typeGroup.Length; i++)
        {
            description ??= typeGroup[i].Type.Description;
        }

        scalarType.Description = description;

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    typeGroup.Select(g => new DirectivesProviderInfo(g.Type, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.FusionPolicy]
                    .MergeDirectives(scalarType, memberDefinitions, mergedSchema);
                DeriveCostDirectives(scalarType, memberDefinitions, mergedSchema, CostCoordinateKind.LeafType, null);
                _directiveMergers[DirectiveNames.SerializeAs]
                    .MergeDirectives(scalarType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.SpecifiedBy]
                    .MergeDirectives(scalarType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag]
                    .MergeDirectives(scalarType, memberDefinitions, mergedSchema);

                AddFusionCostDirectives(scalarType, memberDefinitions);
                AddFusionTypeDirectives(scalarType, typeGroup);

                if (typeGroup.Any(i => i.Type.HasInaccessibleDirective()))
                {
                    scalarType.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        return scalarType;
    }

    /// <summary>
    /// Aggregates multiple union type definitions that share the <i>same name</i> into one unified
    /// union type. This process excludes possible types marked with <c>@internal</c>.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Merge-Union-Types">
    /// Specification
    /// </seealso>
    private MutableUnionTypeDefinition MergeUnionTypes(
        ImmutableArray<TypeInfo> typeGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var firstUnion = typeGroup[0].Type;
        var name = firstUnion.Name;
        var description = firstUnion.Description;
        var unionType = GetOrCreateType<MutableUnionTypeDefinition>(mergedSchema, name);

        for (var i = 1; i < typeGroup.Length; i++)
        {
            description ??= typeGroup[i].Type.Description;
        }

        unionType.Description = description;

        // [UnionMemberName: [{MemberType, UnionType, Schema}, ...], ...].
        var unionMemberGroupByName = typeGroup
            .SelectMany(
                i => ((MutableUnionTypeDefinition)i.Type).Types.AsEnumerable(),
                (i, t) => new UnionMemberInfo(t, (MutableUnionTypeDefinition)i.Type, i.Schema))
            .Where(i => !i.MemberType.IsInternal)
            .GroupBy(i => i.MemberType.Name)
            .ToImmutableArray();

        foreach (var (memberName, _) in unionMemberGroupByName)
        {
            unionType.Types.Add(
                GetOrCreateType<MutableObjectTypeDefinition>(mergedSchema, memberName));
        }

        // Add directives.
        _applyDirectiveActions.Add(
            () =>
            {
                var memberDefinitions =
                    typeGroup.Select(g => new DirectivesProviderInfo(g.Type, g.Schema)).ToImmutableArray();
                _directiveMergers[DirectiveNames.CacheControl]
                    .MergeDirectives(unionType, memberDefinitions, mergedSchema);
                _directiveMergers[DirectiveNames.Tag]
                    .MergeDirectives(unionType, memberDefinitions, mergedSchema);

                AddFusionTypeDirectives(unionType, typeGroup);
                AddFusionContextDirectives(unionType, typeGroup);

                foreach (var (_, memberGroup) in unionMemberGroupByName)
                {
                    AddFusionUnionMemberDirectives(unionType, [.. memberGroup]);
                }

                if (typeGroup.Any(i => i.Type.HasInaccessibleDirective()))
                {
                    unionType.Directives.Add(
                        new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionInaccessible]));
                }
            });

        return unionType;
    }

    /// <summary>
    /// Determines a single input type that strictly honors the constraints of both sources. If
    /// either source requires a non-null value, the merged type also becomes non-null so that no
    /// invalid (e.g., <c>null</c>) data can be introduced at runtime. Conversely, if both sources
    /// allow <c>null</c>, the merged type remains nullable. The same principle applies to list
    /// types, where the more restrictive settings (non-null list or non-null elements) are used.
    /// </summary>
    /// <seealso href="https://graphql.github.io/graphql-federation-spec/draft/#sec-Most-Restrictive-Type">
    /// Specification
    /// </seealso>
    private static IType MostRestrictiveType(
        IType typeA,
        IType typeB)
    {
        var isNullable = typeA is not NonNullType && typeB is not NonNullType;

        if (typeA is NonNullType)
        {
            typeA = typeA.NullableType();
        }

        if (typeB is NonNullType)
        {
            typeB = typeB.NullableType();
        }

        if (typeA is ListType)
        {
            Assert(typeB is ListType);

            var innerTypeA = typeA.InnerType();
            var innerTypeB = typeB.InnerType();
            var innerType = MostRestrictiveType(innerTypeA, innerTypeB);

            return isNullable
                ? new ListType(innerType)
                : new NonNullType(new ListType(innerType));
        }

        Assert(typeA.Equals(typeB, TypeComparison.Structural));

        return isNullable ? typeA : new NonNullType(typeA);
    }

    private static void SetOperationTypes(MutableSchemaDefinition mergedSchema)
    {
        if (mergedSchema.Types.TryGetType(TypeNames.Query, out var queryType))
        {
            mergedSchema.QueryType = (MutableObjectTypeDefinition?)queryType;
        }

        if (mergedSchema.Types.TryGetType(TypeNames.Mutation, out var mutationType)
            && mutationType is MutableObjectTypeDefinition mutationObjectType)
        {
            if (mutationObjectType.Fields.Count == 0)
            {
                mergedSchema.Types.Remove(mutationObjectType);
            }
            else
            {
                mergedSchema.MutationType = mutationObjectType;
            }
        }

        if (mergedSchema.Types.TryGetType(TypeNames.Subscription, out var subscriptionType)
            && subscriptionType is MutableObjectTypeDefinition subscriptionObjectType)
        {
            if (subscriptionObjectType.Fields.Count == 0)
            {
                mergedSchema.Types.Remove(subscriptionObjectType);
            }
            else
            {
                mergedSchema.SubscriptionType = subscriptionObjectType;
            }
        }
    }

    private T GetOrCreateType<T>(MutableSchemaDefinition mergedSchema, string typeName)
        where T : class, INamedTypeSystemMemberDefinition<T>
    {
        if (mergedSchema.Types.TryGetType(typeName, out var existingType))
        {
            return (T)existingType;
        }

        var sourceTypes = _schemas.SelectMany(s => s.Types.Where(t => t.Name == typeName)).ToArray();
        var allInternal =
            sourceTypes.Length != 0
            && sourceTypes.All(t => t is MutableObjectTypeDefinition { IsInternal: true });

        T newType;
        if (allInternal)
        {
            newType = (T)(ITypeDefinition)new InternalMutableObjectTypeDefinition(typeName);
        }
        else
        {
            newType = T.Create(typeName);
        }

        mergedSchema.Types.Add((ITypeDefinition)newType);

        return newType;
    }

    private ITypeDefinition GetOrCreateType(
        MutableSchemaDefinition mergedSchema,
        IType sourceType)
    {
        return sourceType switch
        {
            MutableEnumTypeDefinition e
                => GetOrCreateType<MutableEnumTypeDefinition>(mergedSchema, e.Name),
            MutableInputObjectTypeDefinition i
                => GetOrCreateType<MutableInputObjectTypeDefinition>(mergedSchema, i.Name),
            MutableInterfaceTypeDefinition i
                => GetOrCreateType<MutableInterfaceTypeDefinition>(mergedSchema, i.Name),
            ListType l
                => GetOrCreateType(mergedSchema, l.ElementType),
            MissingType m
                => new MissingType(m.Name),
            NonNullType n
                => GetOrCreateType(mergedSchema, n.NullableType),
            // A reference to an @interfaceObject stand-in is a reference to the interface it stands
            // in for, which is what the merged schema exposes.
            MutableObjectTypeDefinition o
                => IsInterfaceObjectStandIn(o)
                    ? GetOrCreateType<MutableInterfaceTypeDefinition>(mergedSchema, o.Name)
                    : GetOrCreateType<MutableObjectTypeDefinition>(mergedSchema, o.Name),
            MutableScalarTypeDefinition s
                => GetOrCreateType<MutableScalarTypeDefinition>(mergedSchema, s.Name),
            MutableUnionTypeDefinition u
                => GetOrCreateType<MutableUnionTypeDefinition>(mergedSchema, u.Name),
            _
                => throw new ArgumentOutOfRangeException(nameof(sourceType))
        };
    }

    /// <summary>
    /// Adds a public <c>@cost</c> directive with the largest effective source weight when at least
    /// one source has a compatible annotation. Unannotated serving sources contribute their
    /// default weights; partial sources contribute only explicit compatible weights.
    /// </summary>
    private void DeriveCostDirectives(
        IDirectivesProvider member,
        ImmutableArray<DirectivesProviderInfo> memberGroup,
        MutableSchemaDefinition mergedSchema,
        CostCoordinateKind kind,
        IType? coordinateType)
    {
        var declaresCost = false;

        foreach (var (sourceMember, sourceSchema) in memberGroup)
        {
            if (sourceMember.Directives.ContainsName(DirectiveNames.Cost)
                && IsCostDefinitionCompatible(sourceSchema))
            {
                declaresCost = true;
                break;
            }
        }

        if (!declaresCost)
        {
            return;
        }

        var defaultWeight = GetCoordinateDefaultWeight(kind, coordinateType);
        var effectiveWeights = new List<double>(memberGroup.Length);

        foreach (var (sourceMember, sourceSchema) in memberGroup)
        {
            var costDirective = sourceMember.Directives.FirstOrDefault(DirectiveNames.Cost);

            if (costDirective is not null && IsCostDefinitionCompatible(sourceSchema))
            {
                effectiveWeights.Add(CostDirective.From(costDirective).Weight);
            }
            else if (sourceMember is not IOutputFieldDefinition { IsExternal: true })
            {
                effectiveWeights.Add(defaultWeight);
            }
        }

        var publicWeight = CostDirectiveFold.FoldWeights(effectiveWeights);

        member.AddDirective(
            new Directive(
                GetOrAddCostDirectiveDefinition(mergedSchema),
                new ArgumentAssignment(
                    ArgumentNames.Weight, publicWeight.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>
    /// Adds each compatible source's explicit cost weight as a <c>@fusion__cost</c> directive.
    /// Requires the public <c>@cost</c> directive to be present.
    /// </summary>
    private void AddFusionCostDirectives(
        IDirectivesProvider member,
        ImmutableArray<DirectivesProviderInfo> memberGroup)
    {
        if (!member.Directives.ContainsName(DirectiveNames.Cost))
        {
            return;
        }

        foreach (var (sourceMember, sourceSchema) in memberGroup)
        {
            var costDirective = sourceMember.Directives.FirstOrDefault(DirectiveNames.Cost);

            if (costDirective is null || !IsCostDefinitionCompatible(sourceSchema))
            {
                continue;
            }

            member.AddDirective(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionCost],
                    new ArgumentAssignment(
                        ArgumentNames.Schema, new EnumValueNode(_schemaConstantNames[sourceSchema.Name])),
                    new ArgumentAssignment(ArgumentNames.Weight, costDirective.Arguments[ArgumentNames.Weight])));
        }
    }

    private static double GetCoordinateDefaultWeight(CostCoordinateKind kind, IType? coordinateType)
    {
        return kind switch
        {
            CostCoordinateKind.CompositeType => CostDirectiveFold.CompositeTypeDefaultWeight,
            CostCoordinateKind.LeafType => CostDirectiveFold.LeafTypeDefaultWeight,
            CostCoordinateKind.OutputField => CostDirectiveFold.GetOutputFieldDefaultWeight(coordinateType!),
            CostCoordinateKind.InputValue => CostDirectiveFold.GetInputValueDefaultWeight(coordinateType!),
            _ => throw ThrowHelper.UnexpectedCostCoordinateKind(kind)
        };
    }

    /// <summary>
    /// Checks whether the source's <c>@cost</c> definition matches the canonical definition.
    /// A source without its own definition is compatible.
    /// </summary>
    private bool IsCostDefinitionCompatible(MutableSchemaDefinition sourceSchema)
    {
        if (_costDefinitionCompatibility.TryGetValue(sourceSchema, out var compatible))
        {
            return compatible;
        }

        compatible = !sourceSchema.DirectiveDefinitions.TryGetDirective(DirectiveNames.Cost, out var sourceDefinition)
            || DirectiveDefinitionCompatibility.IsSourceCompatibleWithCanonical(
                sourceDefinition.ToSyntaxNode(), s_costCanonicalDefinitionNode, allowArgumentSubset: true);

        _costDefinitionCompatibility.Add(sourceSchema, compatible);
        return compatible;
    }

    private MutableDirectiveDefinition GetOrAddCostDirectiveDefinition(MutableSchemaDefinition mergedSchema)
    {
        if (!mergedSchema.DirectiveDefinitions.TryGetDirective(DirectiveNames.Cost, out var definition))
        {
            definition = CostMutableDirectiveDefinition.Create(mergedSchema);
            mergedSchema.DirectiveDefinitions.Add(definition);
        }

        return definition;
    }

    private void AddFusionEnumValueDirectives(
        MutableEnumValue enumValue,
        ImmutableArray<EnumValueInfo> enumValueGroup)
    {
        foreach (var (_, _, sourceSchema) in enumValueGroup)
        {
            var schema = new EnumValueNode(_schemaConstantNames[sourceSchema.Name]);

            enumValue.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionEnumValue],
                    new ArgumentAssignment(ArgumentNames.Schema, schema)));
        }
    }

    private void AddFusionFieldDirectives(
        MutableOutputFieldDefinition field,
        ImmutableArray<OutputFieldInfo> fieldGroup)
    {
        foreach (var (sourceField, _, sourceSchema) in fieldGroup)
        {
            List<ArgumentAssignment> arguments =
            [
                new(
                    ArgumentNames.Schema,
                    new EnumValueNode(_schemaConstantNames[sourceSchema.Name]))
            ];

            if (!sourceField.Type.Equals(field.Type, TypeComparison.Structural))
            {
                arguments.Add(
                    new ArgumentAssignment(
                        ArgumentNames.SourceType,
                        sourceField.Type.ToTypeNode().Print()));
            }

            if (sourceField.GetProvidesSelectionSet() is { } selectionSet)
            {
                arguments.Add(new ArgumentAssignment(ArgumentNames.Provides, selectionSet));
            }

            if (sourceField.IsExternal)
            {
                arguments.Add(new ArgumentAssignment(ArgumentNames.Partial, true));
            }

            if (SourceExternalFieldMetadata.Contains(
                    sourceSchema,
                    sourceField.DeclaringMember!.Name,
                    sourceField.Name))
            {
                arguments.Add(new ArgumentAssignment(ArgumentNames.SourceExternal, true));
            }

            field.Directives.Add(
                new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionField], arguments));
        }
    }

    private void AddFusionEventStreamDirectives(
        MutableOutputFieldDefinition field,
        ImmutableArray<OutputFieldInfo> fieldGroup)
    {
        EventStreamContribution[]? contributions = null;
        var count = 0;

        foreach (var (sourceField, _, sourceSchema) in fieldGroup)
        {
            foreach (var eventStreamDirective in sourceField.GetEventStreamDirectives())
            {
                contributions ??= new EventStreamContribution[fieldGroup.Length];
                if (count == contributions.Length)
                {
                    Array.Resize(ref contributions, count * 2);
                }

                contributions[count++] = new EventStreamContribution(
                    _schemaConstantNames[sourceSchema.Name],
                    sourceField.IsShareable,
                    eventStreamDirective,
                    ResolveEventStreamTopics(eventStreamDirective, sourceField),
                    GetEventCursorFieldName(sourceField),
                    GetEventCursorArgumentName(sourceField));
            }
        }

        if (count == 0 || contributions is null)
        {
            return;
        }

        var first = contributions[0];

        if (count > 1)
        {
            var allShareable = true;

            for (var i = 0; i < count; i++)
            {
                if (!contributions[i].IsShareable)
                {
                    allShareable = false;
                    break;
                }
            }

            if (!allShareable)
            {
                return;
            }

            var firstKey = EventStreamIdentity.Create(first);

            for (var i = 1; i < count; i++)
            {
                if (!EventStreamIdentity.Create(contributions[i]).Equals(firstKey))
                {
                    return;
                }
            }
        }

        List<ArgumentAssignment> arguments =
        [
            new(ArgumentNames.Schema, new EnumValueNode(first.Schema))
        ];

        arguments.Add(
            new ArgumentAssignment(
                ArgumentNames.Topics,
                new ListValueNode(
                    first.Topics
                        .Select(t => new StringValueNode(t))
                        .ToList())));

        if (first.Directive.Broker is { } broker)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.Broker, broker));
        }

        arguments.Add(
            new ArgumentAssignment(
                ArgumentNames.Message,
                first.Directive.Message.ToString(indented: false)));

        if (first.CursorField is { } cursorField)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.CursorField, cursorField));
        }

        if (first.CursorArgument is { } cursorArgument)
        {
            arguments.Add(new ArgumentAssignment(ArgumentNames.CursorArgument, cursorArgument));
        }

        field.Directives.Add(
            new Directive(
                _fusionDirectiveDefinitions[DirectiveNames.FusionEventStream],
                arguments));
    }

    private readonly record struct EventStreamContribution(
        string Schema,
        bool IsShareable,
        EventStreamDirectiveInfo Directive,
        ImmutableArray<string> Topics,
        string? CursorField,
        string? CursorArgument);

    private static ImmutableArray<string> ResolveEventStreamTopics(
        EventStreamDirectiveInfo directive,
        MutableOutputFieldDefinition sourceField)
    {
        // Author provided non-empty topics: pass through unchanged. (topics: [] is rejected
        // earlier by EventStreamTopicsEmptyRule and never reaches here.)
        if (directive.Topics is { Length: > 0 } topics)
        {
            return topics;
        }

        // Topics omitted: infer "<fieldName>" plus "-{$args.<argName>}" for every argument, in
        // declaration order, that does not carry @eventCursor.
        var builder = new StringBuilder(sourceField.Name);

        foreach (var argument in sourceField.Arguments.AsEnumerable())
        {
            if (argument.HasEventCursorDirective)
            {
                continue;
            }

            builder.Append("-{$args.");
            builder.Append(argument.Name);
            builder.Append('}');
        }

        return [builder.ToString()];
    }

    private static string? GetEventCursorFieldName(MutableOutputFieldDefinition sourceField)
    {
        if (sourceField.Type.AsTypeDefinition() is not MutableComplexTypeDefinition type)
        {
            return null;
        }

        foreach (var field in type.Fields.AsEnumerable())
        {
            if (field.HasEventCursorDirective)
            {
                return field.Name;
            }
        }

        return null;
    }

    private static string? GetEventCursorArgumentName(MutableOutputFieldDefinition sourceField)
    {
        foreach (var argument in sourceField.Arguments.AsEnumerable())
        {
            if (argument.HasEventCursorDirective)
            {
                return argument.Name;
            }
        }

        return null;
    }

    private readonly record struct EventStreamIdentity(
        string? Broker,
        string Topics,
        string Message,
        string? CursorField,
        string? CursorArgument)
    {
        public static EventStreamIdentity Create(EventStreamContribution contribution)
        {
            return new EventStreamIdentity(
                contribution.Directive.Broker,
                NormalizeTopics(contribution.Topics),
                NormalizeSelectionSet(contribution.Directive.Message),
                contribution.CursorField,
                contribution.CursorArgument);
        }
    }

    private static string NormalizeTopics(ImmutableArray<string> topics)
    {
        if (topics.IsDefaultOrEmpty)
        {
            return "";
        }

        var builder = new StringBuilder();
        var first = true;

        foreach (var topic in topics
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal))
        {
            if (!first)
            {
                builder.Append('\0');
            }

            builder.Append(topic);
            first = false;
        }

        return builder.ToString();
    }

    private static string NormalizeSelectionSet(SelectionSetNode selectionSet)
    {
        var builder = new StringBuilder();
        AppendSelectionSet(builder, selectionSet);
        return builder.ToString();
    }

    private static void AppendSelectionSet(StringBuilder builder, SelectionSetNode selectionSet)
    {
        var selections = selectionSet.Selections
            .Select(FormatSelection)
            .Order(StringComparer.Ordinal);
        var first = true;

        foreach (var selection in selections)
        {
            if (!first)
            {
                builder.Append(' ');
            }

            builder.Append(selection);
            first = false;
        }
    }

    private static string FormatSelection(ISelectionNode selection)
    {
        var builder = new StringBuilder();

        switch (selection)
        {
            case FieldNode field:
                if (field.Alias is not null)
                {
                    builder.Append(field.Alias.Value).Append(':');
                }

                builder.Append(field.Name.Value);

                if (field.SelectionSet is not null)
                {
                    builder.Append('{');
                    AppendSelectionSet(builder, field.SelectionSet);
                    builder.Append('}');
                }

                break;

            case InlineFragmentNode inlineFragment:
                builder.Append("...on ");
                builder.Append(inlineFragment.TypeCondition?.Name.Value);
                builder.Append('{');
                AppendSelectionSet(builder, inlineFragment.SelectionSet);
                builder.Append('}');
                break;

            case FragmentSpreadNode fragmentSpread:
                builder.Append("...");
                builder.Append(fragmentSpread.Name.Value);
                break;
        }

        return builder.ToString();
    }

    /// <summary>
    /// Adds a public <c>@listSize</c> directive when at least one source has a compatible annotation.
    /// Partial sources contribute explicit annotations, but their missing annotations do not
    /// contribute the default list size.
    /// </summary>
    private void DeriveListSizeDirectives(
        MutableOutputFieldDefinition member,
        ImmutableArray<DirectivesProviderInfo> memberGroup,
        MutableSchemaDefinition mergedSchema)
    {
        var declaresListSize = false;
        var assumedSizes = new List<int?>();
        var slicingArgumentsPerSource = new List<ImmutableArray<string>>();
        var sizedFieldsPerSource = new List<ImmutableArray<string>>();
        var requireOneSlicingArgumentPerSource = new List<bool?>();
        var slicingArgumentDefaultValues = new List<int?>();
        var servingSourceCount = 0;
        var annotatedServingSourceCount = 0;

        foreach (var (sourceMember, sourceSchema) in memberGroup)
        {
            var isServingSource = sourceMember is not IOutputFieldDefinition { IsExternal: true };

            if (isServingSource)
            {
                servingSourceCount++;
            }

            var listSizeDirective = sourceMember.Directives.FirstOrDefault(DirectiveNames.ListSize);

            if (listSizeDirective is null || !IsListSizeDefinitionCompatible(sourceSchema))
            {
                continue;
            }

            declaresListSize = true;

            if (isServingSource)
            {
                annotatedServingSourceCount++;
            }

            var parsed = ListSizeDirective.From(listSizeDirective);

            assumedSizes.Add(parsed.AssumedSize);
            slicingArgumentsPerSource.Add(parsed.SlicingArguments);
            sizedFieldsPerSource.Add(parsed.SizedFields);
            slicingArgumentDefaultValues.Add(
                ListSizeDirectiveFold.CapSlicingArgumentDefaultValue(
                    parsed.SlicingArgumentDefaultValue,
                    parsed.AssumedSize));
            requireOneSlicingArgumentPerSource.Add(
                parsed.RequireOneSlicingArgument
                    ?? GetSourceDeclaredRequireOneSlicingArgumentDefault(sourceSchema));
        }

        if (!declaresListSize)
        {
            return;
        }

        var argumentAssignments = new List<ArgumentAssignment>();

        // Include the default list size for sources that resolve the field without a compatible annotation.
        // Missing annotations on partial fields do not contribute a default.
        var hasUnannotatedServingSource = annotatedServingSourceCount < servingSourceCount;

        var assumedSize = ListSizeDirectiveFold.FoldAssumedSize(assumedSizes);

        if (hasUnannotatedServingSource)
        {
            assumedSize = ListSizeDirectiveFold.ApplyDefaultListSize(assumedSize, _options.DefaultListSize);
        }

        if (assumedSize is not null)
        {
            argumentAssignments.Add(
                new ArgumentAssignment(ArgumentNames.AssumedSize, new IntValueNode(assumedSize.Value)));
        }

        // Preserve all declared names, including names absent from the composite field.
        var slicingArguments = ListSizeDirectiveFold.FoldNames(slicingArgumentsPerSource);

        if (slicingArguments.Length != 0)
        {
            argumentAssignments.Add(
                new ArgumentAssignment(
                    ArgumentNames.SlicingArguments,
                    new ListValueNode(slicingArguments.Select(a => new StringValueNode(a)).ToList())));
        }

        var sizedFields = ListSizeDirectiveFold.FoldNames(sizedFieldsPerSource);

        if (sizedFields.Length != 0)
        {
            argumentAssignments.Add(
                new ArgumentAssignment(
                    ArgumentNames.SizedFields,
                    new ListValueNode(sizedFields.Select(f => new StringValueNode(f)).ToList())));
        }

        var requireOneSlicingArgument =
            ListSizeDirectiveFold.FoldRequireOneSlicingArgument(requireOneSlicingArgumentPerSource);

        if (requireOneSlicingArgument is not null)
        {
            argumentAssignments.Add(
                new ArgumentAssignment(
                    ArgumentNames.RequireOneSlicingArgument,
                    new BooleanValueNode(requireOneSlicingArgument.Value)));
        }

        var slicingArgumentDefaultValue =
            ListSizeDirectiveFold.FoldSlicingArgumentDefaultValue(slicingArgumentDefaultValues);

        if (slicingArgumentDefaultValue is not null)
        {
            argumentAssignments.Add(
                new ArgumentAssignment(
                    ArgumentNames.SlicingArgumentDefaultValue, new IntValueNode(slicingArgumentDefaultValue.Value)));
        }

        member.AddDirective(new Directive(GetOrAddListSizeDirectiveDefinition(mergedSchema), argumentAssignments));
    }

    /// <summary>
    /// Adds each compatible source's list-size annotation as a <c>@fusion__listSize</c> directive.
    /// Requires the public <c>@listSize</c> directive to be present.
    /// </summary>
    private void AddFusionListSizeDirectives(
        MutableOutputFieldDefinition member,
        ImmutableArray<DirectivesProviderInfo> memberGroup)
    {
        if (!member.Directives.ContainsName(DirectiveNames.ListSize))
        {
            return;
        }

        foreach (var (sourceMember, sourceSchema) in memberGroup)
        {
            var listSizeDirective = sourceMember.Directives.FirstOrDefault(DirectiveNames.ListSize);

            if (listSizeDirective is null || !IsListSizeDefinitionCompatible(sourceSchema))
            {
                continue;
            }

            var fusionArguments = new List<ArgumentAssignment>
            {
                new(ArgumentNames.Schema, new EnumValueNode(_schemaConstantNames[sourceSchema.Name]))
            };

            foreach (var argumentAssignment in listSizeDirective.Arguments)
            {
                fusionArguments.Add(
                    new ArgumentAssignment(
                        argumentAssignment.Name,
                        NormalizeListSizeArgumentValue(argumentAssignment.Name, argumentAssignment.Value)));
            }

            member.AddDirective(
                new Directive(_fusionDirectiveDefinitions[DirectiveNames.FusionListSize], fusionArguments));
        }
    }

    /// <summary>
    /// Converts singleton strings for <c>slicingArguments</c> and <c>sizedFields</c> to one-element lists.
    /// Other values are returned unchanged.
    /// </summary>
    private static IValueNode NormalizeListSizeArgumentValue(string argumentName, IValueNode value)
    {
        if (value is StringValueNode
            && argumentName is ArgumentNames.SlicingArguments or ArgumentNames.SizedFields)
        {
            return new ListValueNode(value);
        }

        return value;
    }

    /// <summary>
    /// Gets the source's declared default for <c>requireOneSlicingArgument</c>, or
    /// <see langword="null"/> when no default is declared.
    /// </summary>
    private static bool? GetSourceDeclaredRequireOneSlicingArgumentDefault(MutableSchemaDefinition sourceSchema)
    {
        if (sourceSchema.DirectiveDefinitions.TryGetDirective(DirectiveNames.ListSize, out var definition)
            && definition.Arguments.TryGetField(ArgumentNames.RequireOneSlicingArgument, out var argument)
            && argument.DefaultValue is BooleanValueNode booleanValueNode)
        {
            return booleanValueNode.Value;
        }

        return null;
    }

    /// <summary>
    /// Checks whether the source's <c>@listSize</c> definition matches the canonical definition.
    /// Sources may omit the <c>slicingArgumentDefaultValue</c> extension or the entire definition.
    /// </summary>
    private bool IsListSizeDefinitionCompatible(MutableSchemaDefinition sourceSchema)
    {
        if (_listSizeDefinitionCompatibility.TryGetValue(sourceSchema, out var compatible))
        {
            return compatible;
        }

        compatible =
            !sourceSchema.DirectiveDefinitions.TryGetDirective(DirectiveNames.ListSize, out var sourceDefinition)
            || DirectiveDefinitionCompatibility.IsSourceCompatibleWithCanonical(
                sourceDefinition.ToSyntaxNode(), s_listSizeCanonicalDefinitionNode, allowArgumentSubset: true);

        _listSizeDefinitionCompatibility.Add(sourceSchema, compatible);
        return compatible;
    }

    private MutableDirectiveDefinition GetOrAddListSizeDirectiveDefinition(MutableSchemaDefinition mergedSchema)
    {
        if (!mergedSchema.DirectiveDefinitions.TryGetDirective(DirectiveNames.ListSize, out var definition))
        {
            definition = ListSizeMutableDirectiveDefinition.Create(mergedSchema);
            mergedSchema.DirectiveDefinitions.Add(definition);
        }

        return definition;
    }

    private void AddFusionImplementsDirectives(
        MutableComplexTypeDefinition complexType,
        ImmutableArray<InterfaceInfo> interfaceGroup)
    {
        foreach (var (sourceInterface, sourceSchema) in interfaceGroup)
        {
            complexType.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionImplements],
                    new ArgumentAssignment(
                        ArgumentNames.Schema,
                        new EnumValueNode(_schemaConstantNames[sourceSchema.Name])),
                    new ArgumentAssignment(ArgumentNames.Interface, sourceInterface.Name)));
        }
    }

    private void AddFusionInputFieldDirectives(
        MutableInputFieldDefinition argument,
        ImmutableArray<FieldArgumentInfo> argumentGroup)
    {
        foreach (var (sourceArgument, _, _, sourceSchema) in argumentGroup)
        {
            List<ArgumentAssignment> arguments =
            [
                new(
                    ArgumentNames.Schema,
                    new EnumValueNode(_schemaConstantNames[sourceSchema.Name]))
            ];

            if (!sourceArgument.Type.Equals(argument.Type, TypeComparison.Structural))
            {
                arguments.Add(
                    new ArgumentAssignment(
                        ArgumentNames.SourceType,
                        sourceArgument.Type.ToTypeNode().Print()));
            }

            argument.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionInputField],
                    arguments));
        }
    }

    private void AddFusionInputFieldDirectives(
        MutableInputFieldDefinition inputField,
        ImmutableArray<InputFieldInfo> inputFieldGroup)
    {
        foreach (var (sourceInputField, _, sourceSchema) in inputFieldGroup)
        {
            List<ArgumentAssignment> arguments =
            [
                new(
                    ArgumentNames.Schema,
                    new EnumValueNode(_schemaConstantNames[sourceSchema.Name]))
            ];

            if (!sourceInputField.Type.Equals(inputField.Type, TypeComparison.Structural))
            {
                arguments.Add(
                    new ArgumentAssignment(
                        ArgumentNames.SourceType,
                        sourceInputField.Type.ToTypeNode().Print()));
            }

            inputField.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionInputField],
                    arguments));
        }
    }

    private void AddFusionRequiresDirectives(
        MutableOutputFieldDefinition field,
        MutableComplexTypeDefinition complexType,
        ImmutableArray<OutputFieldInfo> fieldGroup)
    {
        foreach (var (sourceField, _, sourceSchema) in fieldGroup)
        {
            List<string?> map = [];

            foreach (var argument in sourceField.Arguments)
            {
                var requireDirective = argument.Directives.FirstOrDefault(DirectiveNames.Require);

                if (requireDirective?.Arguments[ArgumentNames.Field] is StringValueNode fieldArg)
                {
                    map.Add(fieldArg.Value);
                }
                else
                {
                    map.Add(null);
                }
            }

            if (map.Any(v => v is not null))
            {
                var schemaArgument = new EnumValueNode(_schemaConstantNames[sourceSchema.Name]);
                var selectedValues = map
                    .Where(f => f is not null)
                    .Select(a => new FieldSelectionMapParser(a).Parse());
                var selectionSet =
                    GetSelectedValueToSelectionSetRewriter(sourceSchema)
                        .Rewrite(selectedValues, complexType);

                var fieldArgument =
                    s_fieldDefinitionRewriter
                        .Rewrite(sourceField.ToSyntaxNode())!
                        .ToString(indented: false);

                var mapArgument = new ListValueNode(
                    map.ConvertAll<IValueNode>(
                        v => v is null ? NullValueNode.Default : new StringValueNode(v)));

                List<ArgumentAssignment> arguments =
                [
                    new(ArgumentNames.Schema, schemaArgument),
                    new(ArgumentNames.Field, fieldArgument),
                    new(ArgumentNames.Map, mapArgument)
                ];

                // The requirements argument is added only when the map selects fields.
                if (selectionSet.Selections.Count > 0)
                {
                    arguments.Insert(
                        1,
                        new ArgumentAssignment(
                            ArgumentNames.Requirements,
                            selectionSet.ToString(indented: false).AsSpan()[2..^2].ToString()));
                }

                field.Directives.Add(
                    new Directive(
                        _fusionDirectiveDefinitions[DirectiveNames.FusionRequires],
                        arguments));
            }
        }
    }

    private void AddFusionTypeDirectives(
        IMutableTypeDefinition type,
        ImmutableArray<TypeInfo> typeGroup)
    {
        foreach (var (_, sourceSchema) in typeGroup)
        {
            var schema = new EnumValueNode(_schemaConstantNames[sourceSchema.Name]);

            type.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionType],
                    new ArgumentAssignment(ArgumentNames.Schema, schema)));
        }
    }

    /// <summary>
    /// Emits a <c>@fusion__interfaceObject(schema:)</c> directive for every source schema that
    /// exposes <paramref name="interfaceType"/> as an <c>@interfaceObject</c> stand-in. Values of
    /// the interface produced by such a schema are opaque, so the executor recovers their concrete
    /// type through a covering interface lookup.
    /// </summary>
    private void AddFusionInterfaceObjectDirectives(
        MutableInterfaceTypeDefinition interfaceType,
        ImmutableArray<TypeInfo> typeGroup)
    {
        foreach (var (sourceType, sourceSchema) in typeGroup)
        {
            if (!IsInterfaceObjectStandIn(sourceType))
            {
                continue;
            }

            interfaceType.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionInterfaceObject],
                    new ArgumentAssignment(
                        ArgumentNames.Schema,
                        new EnumValueNode(_schemaConstantNames[sourceSchema.Name]))));
        }
    }

    private void AddFusionContextDirectives(
        IMutableTypeDefinition type,
        ImmutableArray<TypeInfo> typeGroup)
    {
        foreach (var (sourceType, sourceSchema) in typeGroup)
        {
            var schema = new EnumValueNode(_schemaConstantNames[sourceSchema.Name]);

            foreach (var contextDirective in sourceType.Directives[DirectiveNames.Context])
            {
                type.Directives.Add(
                    new Directive(
                        _fusionDirectiveDefinitions[DirectiveNames.FusionContext],
                        new ArgumentAssignment(ArgumentNames.Schema, schema),
                        new ArgumentAssignment(
                            ArgumentNames.Name,
                            ((StringValueNode)contextDirective.Arguments[ArgumentNames.Name]).Value)));
            }
        }
    }

    private void AddFusionUnionMemberDirectives(
        MutableUnionTypeDefinition unionType,
        ImmutableArray<UnionMemberInfo> unionMemberGroup)
    {
        foreach (var (sourceMemberType, _, sourceSchema) in unionMemberGroup)
        {
            var schema = new EnumValueNode(_schemaConstantNames[sourceSchema.Name]);

            unionType.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionUnionMember],
                    new ArgumentAssignment(ArgumentNames.Schema, schema),
                    new ArgumentAssignment(ArgumentNames.Member, sourceMemberType.Name)));
        }
    }

    private FrozenDictionary<string, ITypeDefinition> CreateFusionTypeDefinitions()
    {
        var definitions = new Dictionary<string, ITypeDefinition>
        {
            // Scalar type definitions.
            {
                TypeNames.FusionFieldDefinition,
                new FusionFieldDefinitionMutableScalarTypeDefinition()
            },
            {
                TypeNames.FusionFieldSelectionMap,
                new FusionFieldSelectionMapMutableScalarTypeDefinition()
            },
            {
                TypeNames.FusionFieldSelectionPath,
                new FusionFieldSelectionPathMutableScalarTypeDefinition()
            },
            {
                TypeNames.FusionFieldSelectionSet,
                new FusionFieldSelectionSetMutableScalarTypeDefinition()
            },
            // Enum type definitions.
            {
                TypeNames.FusionCaseBudgetExceededBehavior,
                new FusionCaseBudgetExceededBehaviorMutableEnumTypeDefinition()
            },
            {
                TypeNames.FusionNodeResolution,
                new FusionNodeResolutionMutableEnumTypeDefinition()
            },
            {
                TypeNames.FusionSchema,
                new FusionSchemaMutableEnumTypeDefinition(_schemaConstantNames)
            },
            {
                TypeNames.FusionShareableFieldRuntimeTypeRouting,
                new FusionShareableFieldRuntimeTypeRoutingMutableEnumTypeDefinition()
            }
        };

        // The connector definitions are only part of an execution schema that has connectors.
        if (_hasConnectors)
        {
            var stringType = BuiltIns.String.Create();

            definitions.Add(
                TypeNames.FusionConnectorErrors,
                new FusionConnectorErrorsMutableInputObjectTypeDefinition(stringType));
            definitions.Add(
                TypeNames.FusionConnectorRequirement,
                new FusionConnectorRequirementMutableInputObjectTypeDefinition(stringType));
            definitions.Add(
                TypeNames.FusionHttpHeader,
                new FusionHttpHeaderMutableInputObjectTypeDefinition(stringType));
        }

        return definitions.ToFrozenDictionary();
    }

    private FrozenDictionary<string, MutableDirectiveDefinition> CreateFusionDirectiveDefinitions()
    {
        var caseBudgetExceededBehaviorType =
            (MutableEnumTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionCaseBudgetExceededBehavior];
        var schemaEnumType =
            (MutableEnumTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionSchema];
        var nodeResolutionType =
            (MutableEnumTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionNodeResolution];
        var shareableFieldRuntimeTypeRoutingType =
            (MutableEnumTypeDefinition)_fusionTypeDefinitions[
                TypeNames.FusionShareableFieldRuntimeTypeRouting];
        var fieldDefinitionType =
            (MutableScalarTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionFieldDefinition];
        var fieldSelectionMapType =
            (MutableScalarTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionFieldSelectionMap];
        var fieldSelectionPathType =
            (MutableScalarTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionFieldSelectionPath];
        var fieldSelectionSetType =
            (MutableScalarTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionFieldSelectionSet];
        var stringType = BuiltIns.String.Create();
        var booleanType = BuiltIns.Boolean.Create();
        var floatType = BuiltIns.Float.Create();
        var intType = BuiltIns.Int.Create();

        var definitions = new Dictionary<string, MutableDirectiveDefinition>
        {
            {
                DirectiveNames.FusionPolicy,
                new FusionPolicyMutableDirectiveDefinition(stringType, booleanType)
            },
            {
                DirectiveNames.FusionCost,
                new FusionCostMutableDirectiveDefinition(schemaEnumType, stringType)
            },
            {
                DirectiveNames.FusionContext,
                new FusionContextMutableDirectiveDefinition(schemaEnumType, stringType)
            },
            {
                DirectiveNames.FusionCostOptions,
                new FusionCostOptionsMutableDirectiveDefinition(
                    intType,
                    floatType,
                    booleanType,
                    caseBudgetExceededBehaviorType)
            },
            {
                DirectiveNames.FusionEnumValue,
                new FusionEnumValueMutableDirectiveDefinition(schemaEnumType)
            },
            {
                DirectiveNames.FusionExecution,
                new FusionExecutionMutableDirectiveDefinition(
                    nodeResolutionType,
                    shareableFieldRuntimeTypeRoutingType)
            },
            {
                DirectiveNames.FusionField,
                new FusionFieldMutableDirectiveDefinition(
                    schemaEnumType,
                    stringType,
                    fieldSelectionSetType,
                    booleanType)
            },
            {
                DirectiveNames.FusionGatewayField,
                new FusionGatewayFieldMutableDirectiveDefinition()
            },
            {
                DirectiveNames.FusionImplements,
                new FusionImplementsMutableDirectiveDefinition(schemaEnumType, stringType)
            },
            {
                DirectiveNames.FusionInaccessible,
                new FusionInaccessibleMutableDirectiveDefinition()
            },
            {
                DirectiveNames.FusionInputField,
                new FusionInputFieldMutableDirectiveDefinition(schemaEnumType, stringType)
            },
            {
                DirectiveNames.FusionInterfaceObject,
                new FusionInterfaceObjectMutableDirectiveDefinition(schemaEnumType)
            },
            {
                DirectiveNames.FusionListSize,
                new FusionListSizeMutableDirectiveDefinition(
                    schemaEnumType,
                    intType,
                    stringType,
                    booleanType)
            },
            {
                DirectiveNames.FusionLookup,
                new FusionLookupMutableDirectiveDefinition(
                    schemaEnumType,
                    fieldSelectionSetType,
                    fieldDefinitionType,
                    fieldSelectionMapType,
                    fieldSelectionPathType,
                    booleanType)
            },
            {
                DirectiveNames.FusionRequires,
                new FusionRequiresMutableDirectiveDefinition(
                    schemaEnumType,
                    fieldSelectionSetType,
                    fieldDefinitionType,
                    fieldSelectionMapType)
            },
            {
                DirectiveNames.FusionSchemaMetadata,
                new FusionSchemaMetadataMutableDirectiveDefinition(
                    stringType,
                    booleanType,
                    _hasConnectors)
            },
            {
                DirectiveNames.FusionEventStream,
                new FusionEventStreamMutableDirectiveDefinition(
                    schemaEnumType,
                    fieldSelectionSetType,
                    stringType)
            },
            {
                DirectiveNames.FusionType,
                new FusionTypeMutableDirectiveDefinition(schemaEnumType)
            },
            {
                DirectiveNames.FusionUnionMember,
                new FusionUnionMemberMutableDirectiveDefinition(schemaEnumType, stringType)
            }
        };

        // The router context definitions are only part of an execution schema that has a router
        // context.
        if (_routerContext is not null)
        {
            definitions.Add(
                DirectiveNames.FusionFromEnvironmentVariable,
                new FusionFromEnvironmentVariableMutableDirectiveDefinition(stringType));
            definitions.Add(
                DirectiveNames.FusionFromHttpContext,
                new FusionFromHttpContextMutableDirectiveDefinition());
            definitions.Add(
                DirectiveNames.FusionFromRouterContext,
                new FusionFromRouterContextMutableDirectiveDefinition(stringType));
            definitions.Add(
                DirectiveNames.FusionFromSettings,
                new FusionFromSettingsMutableDirectiveDefinition(stringType));
        }

        // The connector definitions are only part of an execution schema that has connectors.
        if (_hasConnectors)
        {
            var httpHeaderType =
                (MutableInputObjectTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionHttpHeader];
            var connectorErrorsType =
                (MutableInputObjectTypeDefinition)_fusionTypeDefinitions[TypeNames.FusionConnectorErrors];
            var connectorRequirementType =
                (MutableInputObjectTypeDefinition)_fusionTypeDefinitions[
                    TypeNames.FusionConnectorRequirement];

            definitions.Add(
                DirectiveNames.FusionHttp,
                new FusionHttpMutableDirectiveDefinition(
                    schemaEnumType,
                    stringType,
                    intType,
                    httpHeaderType,
                    connectorErrorsType,
                    connectorRequirementType));
            definitions.Add(
                DirectiveNames.FusionHttpSource,
                new FusionHttpSourceMutableDirectiveDefinition(
                    stringType,
                    httpHeaderType,
                    connectorErrorsType));
            definitions.Add(
                DirectiveNames.FusionMap,
                new FusionMapMutableDirectiveDefinition(
                    schemaEnumType,
                    stringType,
                    connectorRequirementType));
        }

        return definitions.ToFrozenDictionary();
    }

    private void AddFusionDefinitions(MutableSchemaDefinition mergedSchema)
    {
        foreach (var (_, definition) in _fusionTypeDefinitions)
        {
            mergedSchema.Types.Add(definition);
        }

        foreach (var (_, definition) in _fusionDirectiveDefinitions)
        {
            mergedSchema.DirectiveDefinitions.Add(definition);
        }

        mergedSchema.Directives.Add(
            new Directive(
                _fusionDirectiveDefinitions[DirectiveNames.FusionExecution],
                new ArgumentAssignment(
                    ArgumentNames.NodeResolution,
                    new EnumValueNode(
                        _options.NodeResolution switch
                        {
                            NodeResolution.Gateway => "GATEWAY",
                            NodeResolution.SourceSchema => "SOURCE_SCHEMA",
                            _ => throw new InvalidOperationException(
                                $"The node resolution mode '{_options.NodeResolution}' is invalid.")
                        })),
                new ArgumentAssignment(
                    ArgumentNames.ShareableFieldRuntimeTypeRouting,
                    new EnumValueNode(
                        _shareableFieldRuntimeTypeRouting switch
                        {
                            ShareableFieldRuntimeTypeRouting.SourceLocal => "SOURCE_LOCAL",
                            ShareableFieldRuntimeTypeRouting.CommonRuntimeTypes =>
                                "COMMON_RUNTIME_TYPES",
                            _ => throw new InvalidOperationException(
                                "The shareable field runtime type routing mode "
                                + $"'{_shareableFieldRuntimeTypeRouting}' is invalid.")
                        }))));

        var costOptionsArguments = new List<ArgumentAssignment>();

        if (_options.DefaultListSize is { } defaultListSize)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.DefaultListSize, new IntValueNode(defaultListSize)));
        }

        if (_options.MaxFieldCost is { } maxFieldCost)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.MaxFieldCost, new HotChocolate.Language.FloatValueNode(maxFieldCost)));
        }

        if (_options.MaxTypeCost is { } maxTypeCost)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.MaxTypeCost, new HotChocolate.Language.FloatValueNode(maxTypeCost)));
        }

        if (_options.EnforceCostLimits is { } enforceCostLimits)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.EnforceCostLimits, new BooleanValueNode(enforceCostLimits)));
        }

        if (_options.SkipCostAnalyzer is { } skipCostAnalyzer)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.SkipAnalyzer, new BooleanValueNode(skipCostAnalyzer)));
        }

        if (_options.MaxResponseSize is { } maxResponseSize)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.MaxResponseSize, new HotChocolate.Language.FloatValueNode(maxResponseSize)));
        }

        if (_options.CostPlanCacheSize is { } costPlanCacheSize)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.CostPlanCacheSize, new IntValueNode(costPlanCacheSize)));
        }

        if (_options.CaseBudget is { } caseBudget)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(ArgumentNames.CaseBudget, new IntValueNode(caseBudget)));
        }

        if (_options.CaseBudgetExceededBehavior is { } caseBudgetExceededBehavior)
        {
            costOptionsArguments.Add(
                new ArgumentAssignment(
                    ArgumentNames.CaseBudgetExceededBehavior,
                    new EnumValueNode(
                        caseBudgetExceededBehavior switch
                        {
                            CaseBudgetExceededBehavior.EvaluatePerRequest => "EVALUATE_PER_REQUEST",
                            CaseBudgetExceededBehavior.Overestimate => "OVERESTIMATE",
                            _ => throw ThrowHelper.UnexpectedCaseBudgetExceededBehavior(
                                caseBudgetExceededBehavior)
                        })));
        }

        if (costOptionsArguments.Count > 0)
        {
            mergedSchema.Directives.Add(
                new Directive(
                    _fusionDirectiveDefinitions[DirectiveNames.FusionCostOptions],
                    costOptionsArguments));
        }
    }

    private void LiftConnectorKindOntoSchemaMetadata(MutableSchemaDefinition mergedSchema)
    {
        if (!mergedSchema.Types.TryGetType<MutableEnumTypeDefinition>(
            TypeNames.FusionSchema,
            out var schemaEnum))
        {
            return;
        }

        var metadataDirective = _fusionDirectiveDefinitions[DirectiveNames.FusionSchemaMetadata];

        foreach (var schema in _schemas)
        {
            if (schema.Features.Get<ConnectorKindMetadata>() is not { } connectorKind)
            {
                continue;
            }

            if (schemaEnum.Values.TryGetValue(_schemaConstantNames[schema.Name], out var enumValue))
            {
                var currentMetadata =
                    enumValue.Directives.FirstOrDefault(DirectiveNames.FusionSchemaMetadata);
                var arguments = currentMetadata is null
                    ? [new ArgumentAssignment(ArgumentNames.Name, schema.Name)]
                    : currentMetadata.Arguments
                        .Select(static t => new ArgumentAssignment(t.Name, t.Value))
                        .ToList();

                if (arguments.All(static t => t.Name != ArgumentNames.Kind))
                {
                    arguments.Add(new ArgumentAssignment(ArgumentNames.Kind, connectorKind.Kind));
                }

                if (schema.Features.Get<ConnectorOriginMetadata>() is { } origin
                    && arguments.All(static t => t.Name != ArgumentNames.Origin))
                {
                    arguments.Add(new ArgumentAssignment(ArgumentNames.Origin, origin.SchemaName));
                    arguments.Add(
                        new ArgumentAssignment(
                            ArgumentNames.Coordinate,
                            $"{origin.TypeName}.{origin.FieldName}#{origin.Index}"));

                    if (origin.Label is not null)
                    {
                        arguments.Add(new ArgumentAssignment(ArgumentNames.Label, origin.Label));
                    }
                }

                if (schema.Features.Get<ApolloFederationCompatibilityMetadata>()
                        is { AllowNonResolvableInterfaceObjects: true }
                    && arguments.All(
                        static t => t.Name != ArgumentNames.AllowNonResolvableInterfaceObjects))
                {
                    arguments.Add(
                        new ArgumentAssignment(
                            ArgumentNames.AllowNonResolvableInterfaceObjects,
                            true));
                }

                var newMetadata = new Directive(metadataDirective, arguments);

                if (currentMetadata is null)
                {
                    enumValue.Directives.Add(newMetadata);
                }
                else
                {
                    enumValue.Directives.Replace(currentMetadata, newMetadata);
                }
            }
        }
    }

    private ValueSelectionToSelectionSetRewriter GetSelectedValueToSelectionSetRewriter(
        MutableSchemaDefinition schema)
    {
        if (_selectedValueToSelectionSetRewriters.TryGetValue(schema.Name, out var rewriter))
        {
            return rewriter;
        }

        rewriter = new ValueSelectionToSelectionSetRewriter(schema);
        _selectedValueToSelectionSetRewriters.Add(schema.Name, rewriter);

        return rewriter;
    }

    private static bool IsInterfaceObjectStandIn(ITypeDefinition type)
        => type is MutableObjectTypeDefinition objectType
            && objectType.Directives.ContainsName(DirectiveNames.InterfaceObject);

    private static void Assert(bool condition)
    {
        if (!condition)
        {
            throw new InvalidOperationException();
        }
    }
}
