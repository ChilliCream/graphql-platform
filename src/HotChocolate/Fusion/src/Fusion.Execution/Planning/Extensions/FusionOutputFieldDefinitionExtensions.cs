using HotChocolate.Fusion.Types;
using HotChocolate.Types;

namespace HotChocolate.Fusion.Planning;

internal static class FusionOutputFieldDefinitionExtensions
{
    /// <summary>
    /// Determines whether the field is the <c>node</c> field the gateway adds for global
    /// object identification, as opposed to a <c>node</c> field a source schema declares.
    /// </summary>
    public static bool IsGlobalObjectIdentificationNodeField(this FusionOutputFieldDefinition field)
        => field is { Name: "node", IsGatewayField: true, Type: IInterfaceTypeDefinition { Name: "Node" } };
}
