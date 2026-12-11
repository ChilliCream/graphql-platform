using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__http_source</c> directive declares a named HTTP source of an authored connector
/// schema.
/// </summary>
internal sealed class FusionHttpSourceMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FusionHttpSourceMutableDirectiveDefinition(
        MutableScalarTypeDefinition stringType,
        MutableInputObjectTypeDefinition httpHeaderType,
        MutableInputObjectTypeDefinition connectorErrorsType)
        : base(WellKnownDirectiveNames.FusionHttpSource)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Schema,
                new NonNullType(stringType)));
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
                new ListType(new NonNullType(httpHeaderType))));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.PathSegments, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.QueryParams, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.IsSuccess, stringType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Errors,
                connectorErrorsType));

        IsRepeatable = true;

        Locations = DirectiveLocation.Schema;
    }
}
