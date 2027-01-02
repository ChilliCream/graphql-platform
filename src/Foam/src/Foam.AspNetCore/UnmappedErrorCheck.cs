using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Foam.AspNetCore;

internal static class UnmappedErrorCheck
{
    public static void Install(IEndpointRouteBuilder endpoints, bool hasDeclaredErrors)
    {
        var services = endpoints.ServiceProvider;
        var lifetime = services.GetRequiredService<IHostApplicationLifetime>();
        if (lifetime.ApplicationStarted.IsCancellationRequested)
        {
            return;
        }

        var state = ApplicationErrors.For(lifetime);
        state.HasDeclaredErrors |= hasDeclaredErrors;
        if (endpoints is IApplicationBuilder app)
        {
            if (!state.PipelineHookInstalled)
            {
                state.PipelineHookInstalled = true;
                app.Use(next =>
                {
                    Check(services, state);
                    return next;
                });
            }
        }
        else if (!state.PipelineHookInstalled && !state.StartedHookInstalled)
        {
            state.StartedHookInstalled = true;
            lifetime.ApplicationStarted.Register(() => CheckAfterStart(services, state, lifetime));
        }
    }

    private static void Check(IServiceProvider services, ApplicationErrors state)
    {
        if (state.Checked || !state.HasDeclaredErrors)
        {
            return;
        }

        state.Checked = true;
        // Routing keeps its own endpoint list, so this read builds every endpoint a second time and runs its conventions
        // again. ASP.NET Core does the same when OpenAPI or link generation reads the list, and they reuse this one.
        var missing = services
            .GetRequiredService<EndpointDataSource>()
            .Endpoints.Select(static endpoint => endpoint.Metadata.GetMetadata<UnmappedEndpointErrors>())
            .OfType<UnmappedEndpointErrors>()
            .OrderBy(static endpoint => endpoint.DisplayName, StringComparer.Ordinal)
            .ToArray();
        if (missing.Length > 0)
        {
            throw ThrowHelper.UnmappedErrors(missing);
        }
    }

    private static void CheckAfterStart(
        IServiceProvider services,
        ApplicationErrors state,
        IHostApplicationLifetime lifetime)
    {
        try
        {
            Check(services, state);
        }
        catch (InvalidOperationException exception) when (exception.Data["foam.code"] is "FOAM931")
        {
            services
                .GetRequiredService<ILoggerFactory>()
                .CreateLogger(typeof(UnmappedErrorCheck).FullName!)
                .LogCritical("{Diagnostic}", exception.Message);
            Environment.ExitCode = 1;
            lifetime.StopApplication();
        }
    }
}
