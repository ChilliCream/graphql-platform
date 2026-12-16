using System.Reflection;
using HotChocolate.Configuration;
using HotChocolate.Execution;
using HotChocolate.Types;

namespace HotChocolate;

/// <summary>
/// Represents read-only schema options.
/// </summary>
public interface IReadOnlySchemaOptions
{
    /// <summary>
    /// Gets or sets the name of the query type.
    /// </summary>
    string? QueryTypeName { get; }

    /// <summary>
    /// Gets or sets the name of the mutation type.
    /// </summary>
    string? MutationTypeName { get; }

    /// <summary>
    /// Gets or sets the name of the subscription type.
    /// </summary>
    string? SubscriptionTypeName { get; }

    /// <summary>
    /// Defines if the schema allows the query type to be omitted.
    /// </summary>
    bool StrictValidation { get; }

    /// <summary>
    /// Defines if the CSharp XML documentation shall be integrated.
    /// </summary>
    bool UseXmlDocumentation { get; }

    /// <summary>
    /// A delegate which defines the name of the XML documentation file to be read.
    /// Only used if <seealso cref="UseXmlDocumentation"/> is true.
    /// </summary>
    Func<Assembly, string>? ResolveXmlDocumentationFileName { get; }

    /// <summary>
    /// Defines if fields shall be sorted by name.
    /// Default: <c>false</c>
    /// </summary>
    bool SortFieldsByName { get; }

    /// <summary>
    /// Defines if enum values shall be sorted by name.
    /// Default: <c>false</c>
    /// </summary>
    bool SortEnumValuesByName { get; }

    /// <summary>
    /// Defines if types shall be removed from the schema that are
    /// unreachable from the root types.
    /// </summary>
    bool RemoveUnreachableTypes { get; }

    /// <summary>
    /// Defines if unused type system directives shall
    /// be removed from the schema.
    /// </summary>
    bool RemoveUnusedTypeSystemDirectives { get; }

    /// <summary>
    /// Defines the default binding behavior.
    /// </summary>
    BindingBehavior DefaultBindingBehavior { get; }

    /// <summary>
    /// Defines which members shall be by default inferred as GraphQL fields.
    /// This default applies to <see cref="ObjectType"/> and <see cref="ObjectTypeExtension"/>.
    /// </summary>
    FieldBindingFlags DefaultFieldBindingFlags { get; }

    /// <summary>
    /// Defines on which fields a middleware pipeline can be applied on.
    /// </summary>
    FieldMiddlewareApplication FieldMiddleware { get; }

    /// <summary>
    /// Defines if the experimental directive introspection feature shall be enabled.
    /// </summary>
    bool EnableDirectiveIntrospection { get; }

    /// <summary>
    /// Defines if the experimental object type deprecation feature shall be enabled.
    /// </summary>
    bool EnableObjectDeprecation { get; }

    /// <summary>
    /// The default directive visibility when directive introspection is enabled.
    /// </summary>
    DirectiveVisibility DefaultDirectiveVisibility { get; }

    /// <summary>
    /// Disables the concept of internal directives so that all directives are treated as public.
    /// When set to <c>true</c>, this overrides any explicit <c>Internal()</c> calls on
    /// directive types and the <see cref="DefaultDirectiveVisibility"/> setting.
    /// </summary>
    bool DisableInternalDirectives { get; }

    /// <summary>
    /// Defines that the default resolver execution strategy.
    /// </summary>
    ExecutionStrategy DefaultResolverStrategy { get; }

    /// <summary>
    /// Defines if the order of important middleware components shall be validated.
    /// </summary>
    bool ValidatePipelineOrder { get; }

    /// <summary>
    /// Defines if the runtime types of types shall be validated.
    /// </summary>
    bool StrictRuntimeTypeValidation { get; }

    /// <summary>
    /// Defines a delegate that determines if a runtime
    /// is an instance of an <see cref="ObjectType{T}"/>.
    /// </summary>
    IsOfTypeFallback? DefaultIsOfTypeCheck { get; }

    /// <summary>
    /// Defines if flag enums should be inferred as object value nodes
    /// </summary>
    /// <example>
    /// Given the following enum
    /// <br/>
    /// <code>
    /// [Flags]
    /// public enum Example { First, Second, Third }
    ///
    /// public class Query { public Example Loopback(Example input) => input;
    /// </code>
    /// <br/>
    /// The following schema is produced
    /// <br/>
    /// <code>
    /// type Query {
    ///    loopback(input: ExampleFlagsInput!): ExampleFlags
    /// }
    ///
    /// type ExampleFlags {
    ///    isFirst: Boolean!
    ///    isSecond: Boolean!
    ///    isThird: Boolean!
    /// }
    ///
    /// input ExampleFlagsInput {
    ///    isFirst: Boolean
    ///    isSecond: Boolean
    ///    isThird: Boolean
    /// }
    /// </code>
    /// </example>
    bool EnableFlagEnums { get; }

    /// <summary>
    /// Enables the @defer directive.
    /// Defer and stream both are at the moment preview features.
    /// </summary>
    bool EnableDefer { get; }

    /// <summary>
    /// Enables the @stream directive.
    /// Defer and stream both are at the moment preview features.
    /// </summary>
    bool EnableStream { get; }

    /// <summary>
    /// Enables merging of fields whose return types differ only in nullability,
    /// as proposed in GraphQL specification PR 883; defaults to <c>false</c>.
    /// When disabled, such fields are a field selection merging validation error.
    /// </summary>
    bool EnableCovariantFieldMerging { get; }

    /// <summary>
    /// Enables empty selection sets (<c>{ }</c>) on composite fields, on fragments, and in query
    /// and mutation operations, as the GraphQL September 2026 specification allows; defaults to
    /// <c>true</c>. When disabled, an empty selection set is a validation error.
    /// </summary>
    [Obsolete(
        "Empty selection sets are valid as of the GraphQL September 2026 specification "
        + "and are enabled by default. This option will be removed in version 17.")]
    bool EnableEmptySelectionSets { get; }

    /// <summary>
    /// Specified if the leading I shall be stripped from the interface name.
    /// </summary>
    bool StripLeadingIFromInterface { get; }

    /// <summary>
    /// Specifies that the @tag directive shall be registered with the type system.
    /// </summary>
    bool EnableTag { get; }

    /// <summary>
    /// Enables opt-in features functionality, including the <c>@requiresOptIn</c> and
    /// <c>@optInFeatureStability</c> directives. When enabled, schema elements can be marked as
    /// requiring explicit opt-in, and introspection queries can filter results based on opted-in
    /// features.
    /// </summary>
    bool EnableOptInFeatures { get; }

    /// <summary>
    /// Enables semantic introspection, including the <c>__search</c> and <c>__definitions</c>
    /// introspection fields for AI-driven schema discovery.
    /// When core introspection is disabled, semantic introspection is also disabled
    /// regardless of this setting.
    /// </summary>
    bool EnableSemanticIntrospection { get; }

    /// <summary>
    /// Specifies the default dependency injection scope for query fields.
    /// </summary>
    DependencyInjectionScope DefaultQueryDependencyInjectionScope { get; }

    /// <summary>
    /// Specifies the default dependency injection scope for mutation fields.
    /// </summary>
    DependencyInjectionScope DefaultMutationDependencyInjectionScope { get; }

    /// <summary>
    /// Specifies if the elements of paginated root fields should be published
    /// to the DataLoader promise cache.
    /// </summary>
    bool PublishRootFieldPagesToPromiseCache { get; }

    /// <summary>
    /// Specifies that the <see cref="IRequestExecutor"/> should be constructed
    /// lazily.
    /// </summary>
    bool LazyInitialization { get; }

    /// <summary>
    /// Specifies the size of the prepared operation cache.
    /// </summary>
    int PreparedOperationCacheSize { get; }

    /// <summary>
    /// Specifies the size of the operation document cache.
    /// </summary>
    int OperationDocumentCacheSize { get; }

    /// <summary>
    /// Applies the @shareable directive to the PageInfo type.
    /// </summary>
    bool ApplyShareableToPageInfo { get; }

    /// <summary>
    /// Applies the @shareable directive to all connection and edge types.
    /// </summary>
    bool ApplyShareableToConnections { get; }

    /// <summary>
    /// Applies the @shareable directive to all collection segment types.
    /// </summary>
    bool ApplyShareableToCollectionSegments { get; }

    /// <summary>
    /// Applies the @shareable directive to the CollectionSegmentInfo type.
    /// </summary>
    bool ApplyShareableToCollectionSegmentInfo { get; }

    /// <summary>
    /// Applies the @shareable directive to the <c>node(id)</c> and <c>nodes(ids)</c>
    /// field when Global Object Identification is turned on.
    /// </summary>
    bool ApplyShareableToNodeFields { get; }

    /// <summary>
    /// Applies the @inaccessible directive to the <c>node(id)</c> and <c>nodes(ids)</c>
    /// field when Global Object Identification is turned on.
    /// </summary>
    bool ApplyInaccessibleToNodeFields { get; }

    /// <summary>
    /// Applies the @serializeAs directive to scalar types that specify a serialization format.
    /// </summary>
    bool ApplySerializeAsToScalars { get; }

    /// <summary>
    /// Infers @key directives from the arguments of @lookup fields so that the published
    /// source schema describes the entity keys that the lookups resolve.
    /// </summary>
    bool InferKeysFromLookups { get; }
}
