using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@routerContext</c> directive marks an input object type as part of the router context.
/// </summary>
internal sealed class RouterContextMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public RouterContextMutableDirectiveDefinition()
        : base(WellKnownDirectiveNames.RouterContext)
    {
        Description = RouterContextMutableDirectiveDefinition_Description;

        Locations = DirectiveLocation.InputObject;
    }
}
