using HotChocolate.Types;
using HotChocolate.Types.Mutable;
using static HotChocolate.Fusion.Properties.CompositionResources;

namespace HotChocolate.Fusion.Definitions;

/// <summary>
/// The <c>@fromRouterContext</c> directive binds a router context field to another value of the
/// router context.
/// </summary>
internal sealed class FromRouterContextMutableDirectiveDefinition : MutableDirectiveDefinition
{
    public FromRouterContextMutableDirectiveDefinition(MutableScalarTypeDefinition stringType)
        : base(WellKnownDirectiveNames.FromRouterContext)
    {
        Description = FromRouterContextMutableDirectiveDefinition_Description;

        Arguments.Add(
            new MutableInputFieldDefinition(
                WellKnownArgumentNames.Path,
                new NonNullType(stringType))
            {
                Description = FromRouterContextMutableDirectiveDefinition_Argument_Path_Description
            });

        Locations = DirectiveLocation.InputFieldDefinition;
    }
}
