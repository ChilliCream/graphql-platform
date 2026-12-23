using HotChocolate.Adapters.OpenApi.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HotChocolate.Adapters.OpenApi;

internal static class InternalServiceCollectionExtensions
{
    public static IServiceCollection TryAddOpenApiServices(this IServiceCollection applicationServices)
    {
        applicationServices.AddOptions();
        applicationServices.TryAddSingleton<OpenApiManager>();
        applicationServices.AddHostedService<OpenApiShutdownService>();
        return applicationServices;
    }

    public static IServiceCollection ConfigureOpenApiSetup(
        this IServiceCollection applicationServices,
        string schemaName)
    {
        // Always register a named configuration entry, even without a storage,
        // so that OpenApiManager.Names can discover the schema via IConfigureNamedOptions<OpenApiSetup>.
        applicationServices.Configure<OpenApiSetup>(schemaName, static _ => { });
        return applicationServices;
    }

    public static IServiceCollection AddOpenApiSchemaServices(
        this IServiceCollection schemaServices)
    {
        schemaServices.TryAddSingleton<IOpenApiDiagnosticEvents>(sp =>
        {
            var listeners = sp.GetServices<IOpenApiDiagnosticEventListener>().ToArray();
            return listeners.Length switch
            {
                0 => new NoOpOpenApiDiagnosticEventListener(),
                1 => listeners[0],
                _ => new AggregateOpenApiDiagnosticEventListener(listeners)
            };
        });

        return schemaServices;
    }
}
