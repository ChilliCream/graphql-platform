using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__from_router_context</c> directive binds a router context field to another
/// value of the router context.
/// </summary>
internal sealed class FusionFromRouterContextMutableDirectiveDefinition
    : MutableDirectiveDefinition
{
    public FusionFromRouterContextMutableDirectiveDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.FusionFromRouterContext)
    {
        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Path,
                new NonNullType(stringType)));

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
