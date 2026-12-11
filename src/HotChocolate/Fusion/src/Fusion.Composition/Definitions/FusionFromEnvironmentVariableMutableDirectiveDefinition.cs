using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__from_environment_variable</c> directive binds a router context field to an
/// environment variable.
/// </summary>
internal sealed class FusionFromEnvironmentVariableMutableDirectiveDefinition
    : MutableDirectiveDefinition
{
    public FusionFromEnvironmentVariableMutableDirectiveDefinition(
        MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.FusionFromEnvironmentVariable)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Name,
                new NonNullType(stringType)));

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
