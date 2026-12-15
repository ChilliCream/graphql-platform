using static HotChocolate.ApolloFederation.FederationTypeNames;
using static HotChocolate.ApolloFederation.FederationVersionUrls;
using static HotChocolate.ApolloFederation.Properties.FederationResources;

namespace HotChocolate.ApolloFederation.Types;

/// <summary>
/// <code>
/// # federation v1 definition
/// directive @external on FIELD_DEFINITION
///
/// # federation v2 definition (applying on object = shorthand for applying on all fields)
/// directive @external on OBJECT | FIELD_DEFINITION
/// </code>
/// <para>
/// The @external directive is used to mark a field as owned by another service.
/// This allows service A to use fields from service B while also knowing at runtime
/// the types of that field. All the external fields should either be referenced from the @key,
/// @requires or @provides directives field sets.
/// </para>
/// <para>
/// Due to the smart merging of entity types, Federation v2 no longer requires @external directive
/// on @key fields and can be safely omitted from the schema. @external directive is only required
/// on fields referenced by the @requires and @provides directive.
/// </para>
/// <example>
/// type Foo @key(fields: "id") {
///   id: ID!
///   remoteField: String @external
///   localField: String @requires(fields: "remoteField")
/// }
/// </example>
/// </summary>
[Package(Federation20)]
[DirectiveType(ExternalDirective_Name, DirectiveLocation.FieldDefinition | DirectiveLocation.Object)]
[GraphQLDescription(ExternalDirective_Description)]
[ExternalLegacySupport]
public sealed class ExternalDirective
{
    public static ExternalDirective Default { get; } = new();
}
