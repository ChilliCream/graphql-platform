using HotChocolate.Language;
using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using DirectiveLocation = HotChocolate.Types.DirectiveLocation;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@http</c> directive declares the HTTP request that resolves a field of a connector schema.
/// </summary>
internal sealed class HttpMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public HttpMutableDirectiveDefinition(
        MutableScalarTypeDefinition stringType,
        MutableEnumTypeDefinition httpMethodType,
        MutableInputObjectTypeDefinition httpHeaderInputType,
        MutableInputObjectTypeDefinition connectorErrorsInputType)
        : base(WellKnownDirectiveNames.Http)
    {
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Source, stringType));
        Arguments.Add(
            new MutableInputFieldDefinition(WellKnownArgumentNames.Method, httpMethodType)
            {
                DefaultValue = new EnumValueNode("GET")
            });
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Route,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Headers,
                new ListType(new NonNullType(httpHeaderInputType))));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Body, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.QueryParams, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.PathSegments, stringType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Selection,
                new NonNullType(stringType)));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.IsSuccess, stringType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Errors,
                connectorErrorsInputType));

        IsRepeatable = true;

        Locations = DirectiveLocation.FieldDefinition;
    }
}
