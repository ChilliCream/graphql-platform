using System.Collections.Immutable;
using HotChocolate.Fusion.Comparers;
using HotChocolate.Fusion.Connectors;
using HotChocolate.Fusion.Errors;
using HotChocolate.Fusion.Extensions;
using HotChocolate.Fusion.Features;
using HotChocolate.Fusion.Logging;
using HotChocolate.Fusion.Logging.Contracts;
using HotChocolate.Fusion.Mapping;
using HotChocolate.Fusion.Options;
using HotChocolate.Fusion.PostMergeValidationRules;
using HotChocolate.Fusion.PreMergeValidationRules;
using HotChocolate.Fusion.Results;
using HotChocolate.Fusion.RouterContext;
using HotChocolate.Fusion.SourceSchemaValidationRules;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;
using LogSeverity = HotChocolate.Fusion.Logging.LogSeverity;

namespace HotChocolate.Fusion;

internal sealed class SchemaComposer
{
    private readonly IEnumerable<SourceSchemaText> _sourceSchemas;
    private readonly SchemaComposerOptions _schemaComposerOptions;
    private readonly ICompositionLog _log;

    public SchemaComposer(
        IEnumerable<SourceSchemaText> sourceSchemas,
        SchemaComposerOptions schemaComposerOptions,
        ICompositionLog log)
    {
        ArgumentNullException.ThrowIfNull(sourceSchemas);
        ArgumentNullException.ThrowIfNull(schemaComposerOptions);
        ArgumentNullException.ThrowIfNull(log);

        _sourceSchemas = sourceSchemas;
        _schemaComposerOptions = schemaComposerOptions;
        _log = log;
    }

    public CompositionResult<MutableSchemaDefinition> Compose()
    {
        if (!Enum.IsDefined(_schemaComposerOptions.Merger.EnumValuesMergeBehavior))
        {
            return InvalidEnumValuesMergeBehavior(
                $"The enum values merge behavior '{_schemaComposerOptions.Merger.EnumValuesMergeBehavior}' is invalid.",
                SchemaComposer_InvalidEnumValuesMergeBehavior_Resolution);
        }

        if (!Enum.IsDefined(_schemaComposerOptions.Merger.NodeResolution))
        {
            return InvalidNodeResolution(
                $"The node resolution mode '{_schemaComposerOptions.Merger.NodeResolution}' is invalid.",
                SchemaComposer_InvalidNodeResolution_Resolution);
        }

        if (_schemaComposerOptions.Merger.NodeResolution is NodeResolution.SourceSchema
            && !_schemaComposerOptions.Merger.EnableGlobalObjectIdentification)
        {
            return InvalidNodeResolution(
                "Source-schema node resolution requires global object identification to be enabled.",
                SchemaComposer_NodeResolutionRequiresGlobalObjectIdentification_Resolution);
        }

        if (!Enum.IsDefined(
            _schemaComposerOptions.ApolloFederationCompatibility
                .ShareableFieldRuntimeTypeRouting))
        {
            return InvalidShareableFieldRuntimeTypeRouting(
                "The shareable field runtime type routing mode "
                + $"'{_schemaComposerOptions.ApolloFederationCompatibility.ShareableFieldRuntimeTypeRouting}' "
                + "is invalid.",
                SchemaComposer_InvalidShareableFieldRuntimeTypeRouting_Resolution);
        }

        // Parse Source Schemas
        var parsingResult =
            _sourceSchemas.Select(schema =>
            {
                var options = _schemaComposerOptions.SourceSchemas.GetValueOrDefault(schema.Name);

                return new SourceSchemaParser(
                    schema,
                    _log,
                    options?.Parser,
                    options?.InvalidFieldDeprecationSeverity ?? LogSeverity.Warning,
                    options?.IsApolloFederationV1 ?? false).Parse();
            }).Combine();

        if (parsingResult.IsFailure)
        {
            return parsingResult.Errors;
        }

        var schemas =
            parsingResult.Value.ToImmutableSortedSet(new SchemaByNameComparer<MutableSchemaDefinition>());

        // Compose Router Context
        var routerContextComposer = new RouterContextComposer(
            schemas,
            _schemaComposerOptions.RouterContextSourceText,
            _log);
        var routerContextResult = routerContextComposer.Compose();

        if (routerContextResult.IsFailure)
        {
            return routerContextResult.Errors;
        }

        // Preprocess Source Schemas
        var preprocessingResult =
            schemas.Select(schema =>
            {
                var options = _schemaComposerOptions.SourceSchemas.GetValueOrDefault(schema.Name);

                return new SourceSchemaPreprocessor(
                    schema,
                    schemas,
                    _log,
                    options?.Version,
                    options?.Preprocessor,
                    options?.InvalidFieldDeprecationSeverity ?? LogSeverity.Warning,
                    options?.IsApolloFederationV1 ?? false)
                    .Preprocess();
            }).Combine();

        if (preprocessingResult.IsFailure)
        {
            return preprocessingResult.Errors;
        }

        routerContextResult = routerContextComposer.AddTranslatedFields(routerContextResult.Value);
        if (routerContextResult.IsFailure)
        {
            return routerContextResult.Errors;
        }

        // Validate Connector Schemas
        var connectorValidationFailed = false;

        foreach (var schema in schemas)
        {
            if (ConnectorSchemaDetector.IsConnectorSchema(schema)
                && !ConnectorSchemaValidator.Validate(schema, schemas, _log))
            {
                connectorValidationFailed = true;
            }
        }

        if (connectorValidationFailed)
        {
            return ErrorHelper.SourceSchemaValidationFailed();
        }

        // Validate mappings against the authored schema, before splitting changes their coordinates.
        foreach (var schema in schemas)
        {
            SourceMappingValidation.Validate(
                schema,
                routerContextResult.Value,
                ConnectorSchemaDetector.IsConnectorSchema(schema),
                _log);
        }

        if (_log.HasErrors)
        {
            return ErrorHelper.SourceSchemaValidationFailed();
        }

        // Split Connector Schemas
        var splitResult = ConnectorSchemaSplitter.Split(schemas, _log);

        if (splitResult.IsFailure)
        {
            return splitResult.Errors;
        }

        schemas = splitResult.Value;

        var apolloFederationSchemaNames = schemas
            .Where(static schema =>
                schema.Features.Get<ApolloFederation.ConnectorKindMetadata>()?.Kind
                    == "ApolloFederation")
            .Select(static schema => StringUtilities.ToConstantCase(schema.Name))
            .ToHashSet(StringComparer.Ordinal);

        if (_schemaComposerOptions.ApolloFederationCompatibility
                .AllowNonResolvableInterfaceObjects)
        {
            foreach (var schema in schemas)
            {
                if (schema.Features.Get<ApolloFederation.ConnectorKindMetadata>()?.Kind
                    == "ApolloFederation")
                {
                    schema.Features.Set(
                        new ApolloFederation.ApolloFederationCompatibilityMetadata
                        {
                            AllowNonResolvableInterfaceObjects = true
                        });
                }
            }
        }

        // Enrich Source Schemas
        var enrichmentResult =
            schemas.Select(schema => new SourceSchemaEnricher(schema, schemas).Enrich()).Combine();

        if (enrichmentResult.IsFailure)
        {
            return enrichmentResult.Errors;
        }

        // Schemas without connectors do not use the built-in connector types, so they must not
        // take part in validation or merging.
        foreach (var schema in schemas)
        {
            ConnectorTypeInjection.RemoveUnusedTypes(schema);
        }

        // Prune unreachable definitions from each source schema before validation, so types
        // stripped by @excludeByTag (or otherwise unreferenced) are not validated or merged.
        // The removed object and interface types are recorded for post-merge validation.
        if (_schemaComposerOptions.Merger.RemoveUnreferencedDefinitions)
        {
            var preservedTypeNames = MutableSchemaDefinitionExtensions.GetPreservedTypeNames(schemas);
            var preservedDirectiveNames = MutableSchemaDefinitionExtensions.GetPreservedDirectiveNames(schemas);

            foreach (var schema in schemas)
            {
                var removedTypes =
                    schema.RemoveUnreferencedDefinitions(
                        preservedTypeNames,
                        preservedDirectiveNames,
                        seedUnionsAsRoots: true);
                var removedComplexTypes =
                    removedTypes.OfType<MutableComplexTypeDefinition>().ToArray();

                if (removedComplexTypes.Length > 0)
                {
                    schema.Features.Set(new UnreachableTypesMetadata(removedComplexTypes));
                }
            }
        }

        // Validate Source Schemas
        var validationResult =
            new SourceSchemaValidator(schemas, SourceSchemaRules, _log).Validate();

        if (validationResult.IsFailure)
        {
            return validationResult;
        }

        // The built-in connector types are not part of the composition, so connector schemas drop
        // them once their own validation has run.
        foreach (var schema in schemas)
        {
            ConnectorTypeInjection.RemoveTypes(schema);
        }

        // Pre Merge Validation
        var preMergeValidationResult =
            new PreMergeValidator(schemas, CreatePreMergeRules(_schemaComposerOptions), _log)
                .Validate();

        if (preMergeValidationResult.IsFailure)
        {
            return preMergeValidationResult;
        }

        // Merge Source Schemas
        var sourceSchemaMergerOptions = _schemaComposerOptions.Merger;
        var (_, isMergeFailure, mergedSchema, mergeErrors) =
            new SourceSchemaMerger(
                schemas,
                sourceSchemaMergerOptions,
                _schemaComposerOptions.ApolloFederationCompatibility
                    .ShareableFieldRuntimeTypeRouting,
                routerContextResult.Value).Merge();

        if (isMergeFailure)
        {
            return mergeErrors;
        }

        mergedSchema.Features.Set(routerContextResult.Value);

        // Post Merge Validation
        var postMergeValidationResult =
            new PostMergeValidator(mergedSchema, CreatePostMergeRules(_schemaComposerOptions), schemas, _log)
                .Validate();

        if (postMergeValidationResult.IsFailure)
        {
            return postMergeValidationResult;
        }

        // Validate Satisfiability
        var satisfiabilityResult =
            new SatisfiabilityValidator(
                mergedSchema,
                _log,
                _schemaComposerOptions.Satisfiability,
                _schemaComposerOptions.Merger.NodeResolution,
                _schemaComposerOptions.ApolloFederationCompatibility,
                apolloFederationSchemaNames).Validate();

        if (satisfiabilityResult.IsFailure)
        {
            return satisfiabilityResult;
        }

        if (schemas.Any(static schema =>
            schema.Features.Get<ApolloFederation.ConnectorKindMetadata>()?.Kind is "Http" or "Map"
                || schema.Features.Get<RequiresNitroRouter>() is not null))
        {
            mergedSchema.Features.Set(RequiresNitroRouter.Instance);
        }

        return mergedSchema;
    }

    private CompositionError InvalidEnumValuesMergeBehavior(string message, string resolution)
    {
        _log.Write(
            LogEntryBuilder.New()
                .SetMessage(message)
                .SetResolution(resolution)
                .SetCode(LogEntryCodes.InvalidEnumValuesMergeBehavior)
                .SetSeverity(LogSeverity.Error)
                .Build());

        return new CompositionError(message);
    }

    private CompositionError InvalidNodeResolution(string message, string resolution)
    {
        _log.Write(
            LogEntryBuilder.New()
                .SetMessage(message)
                .SetResolution(resolution)
                .SetCode(LogEntryCodes.InvalidNodeResolution)
                .SetSeverity(LogSeverity.Error)
                .Build());

        return new CompositionError(message);
    }

    private CompositionError InvalidShareableFieldRuntimeTypeRouting(string message, string resolution)
    {
        _log.Write(
            LogEntryBuilder.New()
                .SetMessage(message)
                .SetResolution(resolution)
                .SetCode(LogEntryCodes.InvalidShareableFieldRuntimeTypeRouting)
                .SetSeverity(LogSeverity.Error)
                .Build());

        return new CompositionError(message);
    }

    /// <summary>
    /// Gets the rules that run against each source schema, in the order they are applied.
    /// </summary>
    internal static ImmutableArray<object> SourceSchemaRules { get; } =
    [
        new PolicyDirectiveArgumentRule(),
        new PolicyOnInterfaceObjectRule(),
        new ContextNameInvalidRule(),
        new ContextOnInterfaceObjectRule(),
        new CostDirectiveDefinitionRule(),
        new DisallowedInaccessibleElementsRule(),
        new ExternalOnInterfaceRule(),
        new ExternalOverrideCollisionRule(),
        new ExternalProvidesCollisionRule(),
        new ExternalRequireCollisionRule(),
        new ExternalUnusedRule(),
        new EventCursorMarkerRule(),
        new InterfaceObjectKeyMissingRule(),
        new InvalidShareableUsageRule(),
        new IsFieldsHasContextPathRule(),
        new IsInvalidFieldTypeRule(),
        new IsInvalidSyntaxRule(),
        new IsInvalidUsageRule(),
        new KeyDirectiveInFieldsArgumentRule(),
        new KeyFieldsSelectInvalidTypeRule(),
        new KeyInvalidArgumentsRule(),
        new KeyInvalidFieldsTypeRule(),
        new KeyInvalidSyntaxRule(),
        new ListSizeDirectiveArgumentRule(),
        new LookupMustHaveArgumentsRule(),
        new LookupReturnsListRule(),
        new LookupReturnsNonNullableTypeRule(),
        new OverrideFromSelfRule(),
        new OverrideOnInterfaceRule(),
        new ProvidesDirectiveInFieldsArgumentRule(),
        new ProvidesFieldsHasArgumentsRule(),
        new ProvidesFieldsMissingExternalRule(),
        new ProvidesInvalidFieldsRule(),
        new ProvidesInvalidFieldsTypeRule(),
        new ProvidesInvalidSyntaxRule(),
        new ProvidesOnNonCompositeFieldRule(),
        new QueryRootTypeInaccessibleRule(),
        new RequireContextDefaultValueRule(),
        new RequireContextNotSetRule(),
        new RequireContextOnInterfaceRule(),
        new RequireInvalidFieldTypeRule(),
        new RequireInvalidSyntaxRule(),
        new RootMutationUsedRule(),
        new RootQueryUsedRule(),
        new RootSubscriptionUsedRule(),
        new EventStreamMessageInvalidFieldsRule(),
        new EventStreamTopicsEmptyRule()
    ];

    /// <summary>
    /// Creates the rules that run across the source schemas before the merge, in the order they
    /// are applied, configured from the given options.
    /// </summary>
    internal static ImmutableArray<object> CreatePreMergeRules(SchemaComposerOptions options) =>
    [
        new PolicyDirectiveRule(),
        new EnumValuesMismatchRule(options.Merger.EnumValuesMergeBehavior),
        new ExternalArgumentDefaultMismatchRule(),
        new ExternalArgumentMissingRule(),
        new ExternalArgumentTypeMismatchRule(),
        new ExternalMissingOnBaseRule(),
        new ExternalTypeMismatchRule(),
        new FieldArgumentNotSharedRule(),
        new FieldArgumentTypesMergeableRule(),
        new FieldWithMissingRequiredArgumentRule(),
        new InputFieldDefaultMismatchRule(),
        new InputFieldNotSharedRule(),
        new InputFieldTypesMergeableRule(),
        new InputWithMissingRequiredFieldsRule(),
        new InputWithMissingOneOfRule(),
        new InterfaceObjectKeyMismatchRule(),
        new InterfaceObjectNoInterfaceRule(),
        new InvalidFieldSharingRule(),
        new MultipleEventStreamSourcesRule(),
        new OptInFeatureStabilityMismatchRule(),
        new OutputFieldTypesMergeableRule(),
        new SpecifiedByUrlMismatchRule(),
        new TypeKindMismatchRule()
    ];

    /// <summary>
    /// Creates the rules that run against the merged schema, in the order they are applied,
    /// configured from the given options.
    /// </summary>
    internal static ImmutableArray<object> CreatePostMergeRules(SchemaComposerOptions options) =>
    [
        new PolicyInheritedRule(),
        new PolicyTransitiveRequirementsRule(),
        new EmptyMergedEnumTypeRule(),
        new EmptyMergedInputObjectTypeRule(),
        new EmptyMergedInterfaceTypeRule(),
        new EmptyMergedObjectTypeRule(),
        new EmptyMergedUnionTypeRule(),
        new EnumTypeDefaultValueInaccessibleRule(),
        new EventStreamMessageAbstractTypeRequiresTypeNameRule(),
        new ImplementedByInaccessibleRule(),
        new ImplementWithoutDefaultRule(),
        new InterfaceFieldNoImplementationRule(),
        new InterfaceObjectFieldRequiresImplementRule(),
        new InvalidMergedGraphQLRule(),
        new InvalidProjectedFieldSharingRule(),
        new IsInvalidFieldsRule(),
        new KeyInvalidFieldsRule(),
        new NonNullInputFieldIsInaccessibleRule(),
        new NoQueriesRule(),
        new ReferenceToDeprecatedTypeRule(),
        new ReferenceToInaccessibleTypeRule(),
        new ReferenceToInternalTypeRule(),
        new RequireInvalidFieldsRule(),
        new UnreachableSourceFieldRule(options.Satisfiability.IgnoredNonAccessibleFields)
    ];
}
