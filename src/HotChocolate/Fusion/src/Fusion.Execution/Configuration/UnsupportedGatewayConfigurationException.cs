#if !NITRO
namespace HotChocolate.Fusion.Configuration;

/// <summary>
/// The gateway configuration uses features that require Nitro Router.
/// </summary>
public sealed class UnsupportedGatewayConfigurationException : Exception
{
    internal UnsupportedGatewayConfigurationException(string message) : base(message) { }
}
#endif
