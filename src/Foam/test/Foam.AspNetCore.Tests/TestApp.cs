using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Foam.AspNetCore.Tests;

internal static class TestApp
{
    public static async Task<WebApplication> StartAsync(
        Action<WebApplication> configure,
        Action<IServiceCollection>? configureServices = null)
    {
        var app = Create(configureServices);
        configure(app);
        await app.StartAsync(TestContext.Current.CancellationToken);
        return app;
    }

    public static WebApplication Create(Action<IServiceCollection>? configureServices = null)
    {
        // In Development, a parameter that cannot be bound is an exception instead of a response.
        var builder = WebApplication.CreateBuilder(
            new WebApplicationOptions { EnvironmentName = Environments.Production });
        builder.Logging.ClearProviders();
        builder.WebHost.UseTestServer();
        configureServices?.Invoke(builder.Services);
        return builder.Build();
    }
}
