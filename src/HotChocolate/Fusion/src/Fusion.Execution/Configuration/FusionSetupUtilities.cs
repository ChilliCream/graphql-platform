using HotChocolate.Fusion.Types.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace HotChocolate.Fusion.Configuration;

/// <summary>
/// Provides helpers to configure core configuration properties.
/// </summary>
public static class FusionSetupUtilities
{
    /// <summary>
    /// Gets the max supported Fusion version.
    /// </summary>
#if NITRO
    // Only this build asks for the connector format. The other gateway refuses a configuration
    // with connectors only after it has cached it, so it keeps asking for the earlier format.
    public static Version Version => WellKnownVersions.ConnectorGatewayFormatVersion;
#else
    public static Version Version { get; } = new(2, 0, 0, 0);
#endif

    public static IFusionGatewayBuilder Configure(
        IFusionGatewayBuilder builder,
        Action<FusionGatewaySetup> configure)
    {
        builder.Services.Configure(builder.Name, configure);
        return builder;
    }

    /// <summary>
    /// Sets the schema environment properties for the gateway.
    /// </summary>
    /// <param name="builder">
    /// The builder to configure.
    /// </param>
    /// <param name="appId">
    /// The application identifier.
    /// </param>
    /// <param name="environmentName">
    /// The environment name.
    /// </param>
    public static void SetSchemaEnvironment(
        IFusionGatewayBuilder builder,
        string appId,
        string environmentName)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentException.ThrowIfNullOrEmpty(appId);
        ArgumentException.ThrowIfNullOrEmpty(environmentName);

        Configure(
            builder,
            setup => setup.SchemaFeaturesModifiers.Add(
                (_, features) => features.Set(new SchemaEnvironment(appId, environmentName))));
    }

    /// <summary>
    /// Clears the pipeline of the <see cref="IFusionGatewayBuilder"/>.
    /// </summary>
    /// <param name="builder">
    /// The <see cref="IFusionGatewayBuilder"/> to clear the pipeline of.
    /// </param>
    public static void ClearPipeline(IFusionGatewayBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        Configure(builder, static o => o.PipelineModifiers.Clear());
    }
}
