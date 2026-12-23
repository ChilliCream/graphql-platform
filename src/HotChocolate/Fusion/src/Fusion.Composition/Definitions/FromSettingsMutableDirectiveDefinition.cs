using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fromSettings</c> directive binds a router context field to a value of the settings.
/// </summary>
internal sealed class FromSettingsMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FromSettingsMutableDirectiveDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.FromSettings)
    {
        Description = FromSettingsMutableDirectiveDefinition_Description;

        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Path,
                new NonNullType(stringType))
            {
                Description = FromSettingsMutableDirectiveDefinition_Argument_Path_Description
            });

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
