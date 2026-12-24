using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@httpSource</c> directive declares a named HTTP source of a connector schema.
/// </summary>
internal sealed class HttpSourceMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public HttpSourceMutableDirectiveDefinition(
        MutableScalarTypeDefinition stringType,
        MutableInputObjectTypeDefinition httpHeaderInputType,
        MutableInputObjectTypeDefinition connectorErrorsInputType)
        : base(WellKnownDirectiveNames.HttpSource)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.BaseUrl,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Headers,
                new ListType(new NonNullType(httpHeaderInputType))));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.PathSegments, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.QueryParams, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.IsSuccess, stringType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Errors,
                connectorErrorsInputType));

        IsRepeatable = true;

        Locations = DirectiveLocation.Schema;
    }
}
