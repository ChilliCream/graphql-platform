using System.Collections.Frozen;

namespace HotChocolate.Fusion.Logging;

internal static class LogEntryDocumentation
{
    private const string BaseUrl = "https://chillicream.com/docs/fusion/";

    private static readonly FrozenDictionary<string, string> s_conceptPaths = new Dictionary<string, string>
    {
        [LogEntryCodes.AuthenticatedMismatch] = "authentication-and-authorization#authorization",
        [LogEntryCodes.PolicyDirectiveArgumentInvalid] = "authentication-and-authorization#authorization",
        [LogEntryCodes.PolicyGroupCountExceeded] = "authentication-and-authorization#authorization",
        [LogEntryCodes.PolicyInherited] = "authentication-and-authorization#authorization",
        [LogEntryCodes.PolicyOnInterfaceObject] = "authentication-and-authorization#authorization",
        [LogEntryCodes.PolicyTransitiveRequirementsMissing] = "authentication-and-authorization#authorization",
        [LogEntryCodes.ConflictingSourceSchemaName] = "cli#nitro-fusion-compose",
        [LogEntryCodes.EnumValuesMismatch] = "composition",
        [LogEntryCodes.FieldArgumentNotShared] = "composition",
        [LogEntryCodes.FieldArgumentTypesNotMergeable] = "composition",
        [LogEntryCodes.FieldWithMissingRequiredArgument] = "composition",
        [LogEntryCodes.InputFieldDefaultMismatch] = "composition",
        [LogEntryCodes.InputFieldNotShared] = "composition",
        [LogEntryCodes.InputFieldTypesNotMergeable] = "composition",
        [LogEntryCodes.InputWithMissingOneOf] = "composition",
        [LogEntryCodes.InputWithMissingRequiredFields] = "composition",
        [LogEntryCodes.InterfaceFieldNoImplementation] = "composition",
        [LogEntryCodes.InvalidGraphQL] = "composition",
        [LogEntryCodes.InvalidMergedGraphQL] = "composition",
        [LogEntryCodes.OutputFieldTypesNotMergeable] = "composition",
        [LogEntryCodes.RootMutationUsed] = "composition",
        [LogEntryCodes.RootQueryUsed] = "composition",
        [LogEntryCodes.RootSubscriptionUsed] = "composition",
        [LogEntryCodes.SpecifiedByUrlMismatch] = "composition",
        [LogEntryCodes.TypeKindMismatch] = "composition",
        [LogEntryCodes.ConflictingApolloFederationVersion] = "connectors/apollofederation",
        [LogEntryCodes.FederationDirectiveNotSupported] = "connectors/apollofederation",
        [LogEntryCodes.FederationFromContextInvalid] = "connectors/apollofederation",
        [LogEntryCodes.FederationV1DirectiveNotSupported] = "connectors/apollofederation",
        [LogEntryCodes.FederationV1NotSupported] = "connectors/apollofederation",
        [LogEntryCodes.InvalidApolloFederationSupportSettings] = "connectors/apollofederation",
        [LogEntryCodes.InvalidEnumValuesMergeBehavior] = "connectors/apollofederation",
        [LogEntryCodes.InvalidNodeResolution] = "connectors/apollofederation",
        [LogEntryCodes.InvalidShareableFieldRuntimeTypeRouting] = "connectors/apollofederation",
        [LogEntryCodes.InvalidCostPlanCacheSizeSetting] = "cost-analysis",
        [LogEntryCodes.InvalidDefaultListSizeSetting] = "cost-analysis",
        [LogEntryCodes.InvalidMaxFieldCostSetting] = "cost-analysis",
        [LogEntryCodes.InvalidMaxResponseSizeSetting] = "cost-analysis",
        [LogEntryCodes.InvalidMaxTypeCostSetting] = "cost-analysis",
        [LogEntryCodes.RequireContextDefaultValue] = "data-requirements-and-mapping",
        [LogEntryCodes.RequireContextNotSet] = "data-requirements-and-mapping",
        [LogEntryCodes.RequireContextOnInterface] = "data-requirements-and-mapping",
        [LogEntryCodes.RequireInvalidFields] = "data-requirements-and-mapping",
        [LogEntryCodes.RequireInvalidFieldType] = "data-requirements-and-mapping",
        [LogEntryCodes.RequireInvalidSyntax] = "data-requirements-and-mapping",
        [LogEntryCodes.ProvidesDirectiveInFieldsArgument] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ProvidesFieldsHasArguments] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ProvidesFieldsMissingExternal] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ProvidesInvalidFields] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ProvidesInvalidFieldsType] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ProvidesInvalidSyntax] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ProvidesOnNonCompositeField] = "data-requirements-and-mapping#declaring-contextually-available-fields",
        [LogEntryCodes.ContextNameInvalid] = "directives-reference#context",
        [LogEntryCodes.ContextOnInterfaceObject] = "directives-reference#context",
        [LogEntryCodes.IsFieldsHasContextPath] = "entities-and-lookups",
        [LogEntryCodes.IsInvalidFields] = "entities-and-lookups",
        [LogEntryCodes.IsInvalidFieldType] = "entities-and-lookups",
        [LogEntryCodes.IsInvalidSyntax] = "entities-and-lookups",
        [LogEntryCodes.IsInvalidUsage] = "entities-and-lookups",
        [LogEntryCodes.KeyDirectiveInFieldsArgument] = "entities-and-lookups",
        [LogEntryCodes.KeyFieldsSelectInvalidType] = "entities-and-lookups",
        [LogEntryCodes.KeyInvalidArguments] = "entities-and-lookups",
        [LogEntryCodes.KeyInvalidFields] = "entities-and-lookups",
        [LogEntryCodes.KeyInvalidFieldsType] = "entities-and-lookups",
        [LogEntryCodes.KeyInvalidSyntax] = "entities-and-lookups",
        [LogEntryCodes.LookupMustHaveArguments] = "entities-and-lookups",
        [LogEntryCodes.LookupReturnsList] = "entities-and-lookups",
        [LogEntryCodes.LookupReturnsNonNullableType] = "entities-and-lookups",
        [LogEntryCodes.UnreachableSourceField] = "entities-and-lookups",
        [LogEntryCodes.UnsatisfiableQueryPath] = "entities-and-lookups",
        [LogEntryCodes.InvalidFieldSharing] = "field-ownership-and-sharing",
        [LogEntryCodes.InvalidShareableUsage] = "field-ownership-and-sharing",
        [LogEntryCodes.ExternalArgumentDefaultMismatch] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalArgumentMissing] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalArgumentTypeMismatch] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalMissingOnBase] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalOnInterface] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalOverrideCollision] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalProvidesCollision] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalRequireCollision] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalTypeMismatch] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ExternalUnused] = "field-ownership-and-sharing#contextual-field-availability",
        [LogEntryCodes.ImplementWithoutDefault] = "interface-objects",
        [LogEntryCodes.InterfaceObjectFieldRequiresImplement] = "interface-objects",
        [LogEntryCodes.InterfaceObjectKeyMismatch] = "interface-objects",
        [LogEntryCodes.InterfaceObjectKeyMissing] = "interface-objects",
        [LogEntryCodes.InterfaceObjectNoInterface] = "interface-objects",
        [LogEntryCodes.InvalidProjectedFieldSharing] = "interface-objects",
        [LogEntryCodes.SourceSchemaDevUrlMissing] = "local-development#what-happens-when-a-gateway-starts",
        [LogEntryCodes.SourceSchemaUrlVariableUnresolved] = "local-development#what-happens-when-a-gateway-starts",
        [LogEntryCodes.DisallowedInaccessible] = "schema-exposure-and-evolution",
        [LogEntryCodes.EmptyMergedEnumType] = "schema-exposure-and-evolution",
        [LogEntryCodes.EmptyMergedInputObjectType] = "schema-exposure-and-evolution",
        [LogEntryCodes.EmptyMergedInterfaceType] = "schema-exposure-and-evolution",
        [LogEntryCodes.EmptyMergedObjectType] = "schema-exposure-and-evolution",
        [LogEntryCodes.EmptyMergedUnionType] = "schema-exposure-and-evolution",
        [LogEntryCodes.EnumTypeDefaultValueInaccessible] = "schema-exposure-and-evolution",
        [LogEntryCodes.ImplementedByInaccessible] = "schema-exposure-and-evolution",
        [LogEntryCodes.NonNullInputFieldIsInaccessible] = "schema-exposure-and-evolution",
        [LogEntryCodes.NoQueries] = "schema-exposure-and-evolution",
        [LogEntryCodes.OptInFeatureStabilityMismatch] = "schema-exposure-and-evolution",
        [LogEntryCodes.QueryRootTypeInaccessible] = "schema-exposure-and-evolution",
        [LogEntryCodes.ReferenceToDeprecatedType] = "schema-exposure-and-evolution",
        [LogEntryCodes.ReferenceToInaccessibleType] = "schema-exposure-and-evolution",
        [LogEntryCodes.ReferenceToInternalType] = "schema-exposure-and-evolution",
        [LogEntryCodes.OverrideFromSelf] = "schema-exposure-and-evolution#migrating-field-ownership-between-subgraphs",
        [LogEntryCodes.OverrideOnInterface] = "schema-exposure-and-evolution#migrating-field-ownership-between-subgraphs",
        [LogEntryCodes.CursorArgumentNotString] = "subscriptions",
        [LogEntryCodes.CursorArgumentRequiresCursorField] = "subscriptions",
        [LogEntryCodes.CursorFieldNotString] = "subscriptions",
        [LogEntryCodes.CursorMarkerOnNonSubscriptionField] = "subscriptions",
        [LogEntryCodes.EventStreamMessageAbstractTypeRequiresTypeName] = "subscriptions",
        [LogEntryCodes.EventStreamMessageInvalidFields] = "subscriptions",
        [LogEntryCodes.EventStreamTopicsEmpty] = "subscriptions",
        [LogEntryCodes.MultipleCursorArguments] = "subscriptions",
        [LogEntryCodes.MultipleCursorFields] = "subscriptions",
        [LogEntryCodes.MultipleEventStreamSources] = "subscriptions"
    }.ToFrozenDictionary();

    private static readonly FrozenDictionary<string, (string DocumentationUrl, string ConceptUrl)> s_urls =
        s_conceptPaths.ToFrozenDictionary(
            entry => entry.Key,
            entry => (
                $"{BaseUrl}composition-errors/{entry.Key.ToLowerInvariant().Replace('_', '-')}",
                BaseUrl + entry.Value));

    internal static IReadOnlyDictionary<string, string> ConceptPaths => s_conceptPaths;

    /// <summary>
    /// Gets the URL of the docs page of the composition code, or <c>null</c> when the code is not a
    /// composition code.
    /// </summary>
    public static string? GetDocumentationUrl(string code)
        => s_urls.TryGetValue(code, out var urls) ? urls.DocumentationUrl : null;

    /// <summary>
    /// Gets the URL of the docs for the concept behind the composition code, or <c>null</c> when the
    /// code is not a composition code.
    /// </summary>
    public static string? GetConceptUrl(string code)
        => s_urls.TryGetValue(code, out var urls) ? urls.ConceptUrl : null;
}
