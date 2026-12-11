using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using DirectiveLocation = HotChocolate.Types.DirectiveLocation;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__http</c> directive specifies the HTTP request that resolves a field, or an
/// internal lookup of the type, in a generated connector source schema.
/// </summary>
internal sealed class FusionHttpMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FusionHttpMutableDirectiveDefinition(
        MutableEnumTypeDefinition schemaEnumType,
        MutableScalarTypeDefinition stringType,
        MutableScalarTypeDefinition intType,
        MutableInputObjectTypeDefinition httpHeaderType,
        MutableInputObjectTypeDefinition connectorErrorsType,
        MutableInputObjectTypeDefinition connectorRequirementType)
        : base(WellKnownDirectiveNames.FusionHttp)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Schema,
                new NonNullType(schemaEnumType)));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Source, stringType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Method,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Route,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Headers,
                new ListType(new NonNullType(httpHeaderType))));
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
                connectorErrorsType));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Requirements,
                new ListType(new NonNullType(connectorRequirementType))));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.BatchArgument, stringType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.BatchMaxSize, intType));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.BatchKey, stringType));

        IsRepeatable = true;

        Locations =
            DirectiveLocation.FieldDefinition
            | DirectiveLocation.Object
            | DirectiveLocation.Interface
            | DirectiveLocation.Union;
    }
}
