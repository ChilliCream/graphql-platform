using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__from_settings</c> directive binds a router context field to a value of the
/// settings.
/// </summary>
internal sealed class FusionFromSettingsMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FusionFromSettingsMutableDirectiveDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.FusionFromSettings)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Path,
                new NonNullType(stringType)));
        Arguments.Add(new MutableInputFieldDefinition(WellKnownArgumentNames.Schema, stringType));

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
