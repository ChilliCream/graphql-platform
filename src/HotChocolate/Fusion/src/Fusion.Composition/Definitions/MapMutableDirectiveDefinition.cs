using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@map</c> directive declares how a field of a connector schema is mapped from the
/// response of its parent.
/// </summary>
internal sealed class MapMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public MapMutableDirectiveDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.Map)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Selection,
                new NonNullType(stringType)));

        Locations = DirectiveLocation.FieldDefinition;
    }
}
