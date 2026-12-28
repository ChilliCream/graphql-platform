using System.Diagnostics.CodeAnalysis;
using HotChocolate;
using HotChocolate.AspNetCore;
using HotChocolate.AspNetCore.Formatters;
using HotChocolate.AspNetCore.Instrumentation;
using HotChocolate.AspNetCore.Parsers;
using HotChocolate.AspNetCore.Subscriptions.Protocols;
using HotChocolate.AspNetCore.Subscriptions.Protocols.Apollo;
using HotChocolate.AspNetCore.Subscriptions.Protocols.GraphQLOverWebSocket;
using HotChocolate.Execution;
using HotChocolate.Fusion.AspNetCore;
using HotChocolate.Fusion.Configuration;
using HotChocolate.Fusion.Policies;
using HotChocolate.Language;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Microsoft.Extensions.DependencyInjection;

public static class FusionServerServiceCollectionExtensions
{
    public static IFusionGatewayBuilder AddGraphQLGatewayServer(
        this IServiceCollection services,
        string? name = null,
        int maxAllowedRequestSize = ServerDefaults.MaxAllowedRequestSize,
        bool disableDefaultSecurity = false)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentOutOfRangeException.ThrowIfNegative(maxAllowedRequestSize);

        var builder = services
            .AddGraphQLGateway(name)
            .AddGraphQLGatewayServerCore(maxAllowedRequestSize)
            .AddStartupInitialization()
            .AddDefaultHttpRequestInterceptor()
            .AddSubscriptionServices();

        if (!disableDefaultSecurity)
        {
            builder.DisableIntrospection(
                (sp, _) =>
                {
                    var environment = sp.GetService<IHostEnvironment>();
                    return environment?.IsDevelopment() != true;
                });
            builder.AddMaxAllowedFieldCycleDepthRule();
        }
        else
        {
            builder.ModifyCostOptions(o => o.EnforceCostLimits = false);
        }

        return builder;
    }

    private static IFusionGatewayBuilder AddGraphQLGatewayServerCore(
        this IFusionGatewayBuilder builder,
        int maxAllowedRequestSize = ServerDefaults.MaxAllowedRequestSize)
    {
        KeepClosedType(typeof(OptionsMonitor<GraphQLServerOptions>));
        KeepClosedType(typeof(OptionsFactory<GraphQLServerOptions>));

        builder.ConfigureSchemaServices((applicationServices, sc) =>
        {
            sc.TryAddSingleton<ITimeProvider, DefaultTimeProvider>();

            sc.TryAddSingleton<IAuthenticationSchemeLookup>(
                _ => new AspNetCoreAuthenticationSchemeLookup(
                    applicationServices.GetService<IAuthenticationSchemeProvider>()));

            sc.TryAddSingleton<IHttpResponseFormatter>(
                sp => DefaultHttpResponseFormatter.Create(
                    new HttpResponseFormatterOptions { HttpTransportVersion = HttpTransportVersion.Latest },
                    sp.GetRequiredService<ITimeProvider>(),
                    IncrementalDeliveryFormat.Version_0_2));

            sc.TryAddSingleton<IHttpRequestParser>(
                sp => new DefaultHttpRequestParser(
                    sp.GetRequiredService<IDocumentCache>(),
                    sp.GetRequiredService<IDocumentHashProvider>(),
                    maxAllowedRequestSize,
                    sp.GetRequiredService<ParserOptions>()));
            sc.TryAddSingleton(new HttpRequestLimits(maxAllowedRequestSize));

            sc.TryAddSingleton<IServerDiagnosticEvents>(sp =>
            {
                var listeners = sp.GetServices<IServerDiagnosticEventListener>().ToArray();
                return listeners.Length switch
                {
                    0 => new NoopServerDiagnosticEventListener(),
                    1 => listeners[0],
                    _ => new AggregateServerDiagnosticEventListener(listeners)
                };
            });

            sc.TryAddSingleton(schemaServices =>
            {
                var schemaName = schemaServices.GetRequiredService<ISchemaDefinition>().Name;
                var serverOptions = applicationServices
                    .GetRequiredService<IOptionsMonitor<GraphQLServerOptions>>()
                    .Get(schemaName);
                return new ExecutionConcurrencyGate(serverOptions.MaxConcurrentExecutions);
            });

            sc.TryAddSingleton(
                static sp => new ExecutorSession(sp.GetRequiredService<IRequestExecutor>()));
        });

        return builder;
    }

    // References a closed generic type that dependency injection creates at run time,
    // so that a Native AOT binary contains the type.
    private static void KeepClosedType(
        [DynamicallyAccessedMembers(DynamicallyAccessedMemberTypes.PublicConstructors)] Type type)
        => GC.KeepAlive(type);

    private static IFusionGatewayBuilder AddStartupInitialization(
        this IFusionGatewayBuilder builder)
    {
        builder.Services.AddHostedService<FusionRequestExecutorWarmupService>();

        return builder;
    }

    private static IFusionGatewayBuilder AddDefaultHttpRequestInterceptor(
        this IFusionGatewayBuilder builder)
        => builder.ConfigureSchemaServices(
            (_, s) => s.TryAddSingleton<IHttpRequestInterceptor, DefaultHttpRequestInterceptor>());

    private static IFusionGatewayBuilder AddSubscriptionServices(
        this IFusionGatewayBuilder builder)
        => builder
            .ConfigureSchemaServices((_, s) =>
            {
                s.TryAddSingleton<ISocketSessionInterceptor, DefaultSocketSessionInterceptor>();
                s.TryAddSingleton<IWebSocketPayloadFormatter>(_ => new DefaultWebSocketPayloadFormatter());
            })
            .AddApolloProtocol()
            .AddGraphQLOverWebSocketProtocol();

    private static IFusionGatewayBuilder AddApolloProtocol(
        this IFusionGatewayBuilder builder)
        => builder.ConfigureSchemaServices(
            (_, s) => s.AddSingleton<IProtocolHandler>(
                sp => new ApolloSubscriptionProtocolHandler(
                    sp.GetRequiredService<ISocketSessionInterceptor>(),
                    sp.GetRequiredService<IWebSocketPayloadFormatter>(),
                    sp.GetRequiredService<ParserOptions>(),
                    sp.GetRequiredService<IServerDiagnosticEvents>())));

    private static IFusionGatewayBuilder AddGraphQLOverWebSocketProtocol(
        this IFusionGatewayBuilder builder)
        => builder.ConfigureSchemaServices(
            (_, s) => s.AddSingleton<IProtocolHandler>(
                sp => new GraphQLOverWebSocketProtocolHandler(
                    sp.GetRequiredService<ISocketSessionInterceptor>(),
                    sp.GetRequiredService<IWebSocketPayloadFormatter>(),
                    sp.GetRequiredService<IDocumentCache>(),
                    sp.GetRequiredService<IDocumentHashProvider>(),
                    sp.GetRequiredService<ParserOptions>(),
                    sp.GetRequiredService<IServerDiagnosticEvents>())));
}
