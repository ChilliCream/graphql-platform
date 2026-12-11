#if !NITRO
namespace HotChocolate.Fusion.Configuration;

internal static class ThrowHelper
{
    public static UnsupportedGatewayConfigurationException ConnectorRequiresNitroRouter(string origin)
        => new($"The source schema '{origin}' uses HTTP connectors, which require Nitro Router. "
            + "This gateway cannot execute the configuration.");

    public static UnsupportedGatewayConfigurationException RequirementRequiresNitroRouter(
        string typeName,
        string fieldName,
        string schemaName)
        => new($"The requirement on '{typeName}.{fieldName}' in source schema '{schemaName}' uses mapping functions "
            + "or the router context, which require Nitro Router. This gateway cannot execute the configuration.");
}
#endif
