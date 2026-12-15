using System.Runtime.CompilerServices;
using HotChocolate.Language.Utilities;
using HotChocolate.Serialization;
using static HotChocolate.ApolloFederation.FederationTypeNames;
using static HotChocolate.ApolloFederation.Properties.FederationResources;

namespace HotChocolate.ApolloFederation.Types;

/// <summary>
/// <para>
/// A new object type called _Service must be created.
/// This type must have an sdl: String! field which exposes the SDL of the service's schema.
/// </para>
/// <para>
/// This SDL (schema definition language) is a printed version of the service's
/// schema including the annotations of federation directives. This SDL does not
/// include the additions of the federation spec.
/// </para>
/// </summary>
[ObjectType(ServiceType_Name)]
[GraphQLDescription(ServiceType_Description)]
// ReSharper disable once InconsistentNaming
public sealed class _Service
{
    private static readonly SchemaFormatterOptions s_formatterOptions =
        new() { IncludeInternalDirectives = false };
    private static readonly ConditionalWeakTable<Schema, string> s_sdl = [];

    [GraphQLName(WellKnownFieldNames.Sdl)]
    public string GetSdl(Schema schema)
        => s_sdl.GetValue(
            schema,
            static s => SchemaFormatter.FormatAsDocument(s, s_formatterOptions).Print());
}
