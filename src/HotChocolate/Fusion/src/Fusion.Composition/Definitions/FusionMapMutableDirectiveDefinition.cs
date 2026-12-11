using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__map</c> directive specifies how a field in a generated connector source schema
/// is mapped from the response of its parent.
/// </summary>
internal sealed class FusionMapMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FusionMapMutableDirectiveDefinition(
        MutableEnumTypeDefinition schemaEnumType,
        MutableScalarTypeDefinition stringType,
        MutableInputObjectTypeDefinition connectorRequirementType)
        : base(WellKnownDirectiveNames.FusionMap)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Schema,
                new NonNullType(schemaEnumType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Selection,
                new NonNullType(stringType)));
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Requirements,
                new ListType(new NonNullType(connectorRequirementType))));

        IsRepeatable = true;

        Locations = DirectiveLocation.FieldDefinition;
    }
}
