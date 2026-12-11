using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fromEnvironmentVariable</c> directive binds a router context field to an environment
/// variable.
/// </summary>
internal sealed class FromEnvironmentVariableMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FromEnvironmentVariableMutableDirectiveDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.FromEnvironmentVariable)
    {
        Description = FromEnvironmentVariableMutableDirectiveDefinition_Description;

        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType))
            {
                Description = FromEnvironmentVariableMutableDirectiveDefinition_Argument_Name_Description
            });

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
