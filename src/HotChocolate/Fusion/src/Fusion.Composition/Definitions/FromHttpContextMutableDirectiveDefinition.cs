using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fromHttpContext</c> directive binds a router context field to the context of the
/// incoming HTTP request.
/// </summary>
internal sealed class FromHttpContextMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FromHttpContextMutableDirectiveDefinition()
        : base(WellKnownDirectiveNames.FromHttpContext)
    {
        Description = FromHttpContextMutableDirectiveDefinition_Description;

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
