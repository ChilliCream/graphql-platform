using HotChocolate.Types;
using HotChocolate.Types.Mutable;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fusion__from_http_context</c> directive binds a router context field to the context
/// of the incoming HTTP request.
/// </summary>
internal sealed class FusionFromHttpContextMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FusionFromHttpContextMutableDirectiveDefinition()
        : base(WellKnownDirectiveNames.FusionFromHttpContext)
    {
        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
