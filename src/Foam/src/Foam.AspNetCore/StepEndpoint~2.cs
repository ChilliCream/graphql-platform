using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace Foam.AspNetCore;

/// <summary>
/// Maps endpoints that run the step returned by their handler. ASP.NET Core binds the parameters of the handler.
/// </summary>
internal static class StepEndpoint<T, TError>
{
    private static readonly Type[] s_declaredErrors =
        typeof(TError) == typeof(Never)
            ? []
            : typeof(TError).DeclaringType?.GetCustomAttribute<StepContractAttribute>()?.Errors ?? [];

    public static RouteHandlerBuilder Map(
        IEndpointRouteBuilder endpoints,
        string pattern,
        Delegate handler,
        string httpMethod)
    {
        var route = RouteHandlerServices.Map(
            endpoints,
            pattern,
            handler,
            [httpMethod],
            InferMetadata,
            CreateRequestDelegate);
        if (s_declaredErrors.Length > 0)
        {
            UnmappedErrorCheck.Install(endpoints, hasDeclaredErrors: true);
        }

        return route;
    }

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = StepEndpointRouteBuilderExtensions.TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = StepEndpointRouteBuilderExtensions.AotJustification)]
    private static RequestDelegateMetadataResult InferMetadata(
        MethodInfo handler,
        RequestDelegateFactoryOptions? options)
    {
        var metadata = options!.EndpointBuilder!.Metadata;
        var firstInferred = metadata.Count;
        var result = RequestDelegateFactory.InferMetadata(handler, options);

        // The inferred handler response precedes metadata added by parameter and return-type providers.
        for (var i = firstInferred; i < metadata.Count; i++)
        {
            if (metadata[i] is ProducesResponseTypeMetadata { StatusCode: StatusCodes.Status200OK } response
                && response.Type == handler.ReturnType)
            {
                // A cookie marker before the response belongs to JSON body binding, not to the return type.
                if (typeof(T) != typeof(Unit)
                    && (i == firstInferred || metadata[i - 1] is not IDisableCookieRedirectMetadata)
                    && i + 1 < metadata.Count
                    && metadata[i + 1] is IDisableCookieRedirectMetadata)
                {
                    metadata.RemoveAt(i + 1);
                }

                metadata.RemoveAt(i);
                break;
            }
        }

        if (typeof(T) == typeof(Unit))
        {
            metadata.Add(new ProducesResponseTypeMetadata(StatusCodes.Status204NoContent, typeof(void)));
        }
        else
        {
            RequestDelegateFactory.InferMetadata(((Func<T>)Value).Method, options);
        }

        return result;

        static T Value() => default!;
    }

    private static async ValueTask<object?> RunStepAsync(
        EndpointFilterInvocationContext context,
        EndpointFilterDelegate next,
        EndpointErrorMappings mappings)
    {
        var result = await next(context).ConfigureAwait(false);

        // Filters also run when a parameter could not be bound. The handler is then not called, and the result is
        // the empty response of ASP.NET Core.
        if (result is not IStep<T, TError> step)
        {
            return result;
        }

        var httpContext = context.HttpContext;
        var services = httpContext.RequestServices;
        var executor = services.GetService<IStepExecutor>() ?? new StepExecutor(services);
        var outcome = await executor.ExecuteAsync(step, httpContext.RequestAborted).ConfigureAwait(false);
        if (!outcome.IsOk)
        {
            return mappings.Map(outcome.Error);
        }

        return typeof(T) == typeof(Unit) ? TypedResults.NoContent() : outcome.Value;
    }

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = StepEndpointRouteBuilderExtensions.TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = StepEndpointRouteBuilderExtensions.AotJustification)]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(Microsoft.Extensions.Primitives.StringValues))]
    [DynamicDependency(DynamicallyAccessedMemberTypes.All, typeof(RequestDelegateFactory))]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.All,
        "Microsoft.AspNetCore.Http.HttpResults.EmptyHttpResult",
        "Microsoft.AspNetCore.Http.Results")]
    private static RequestDelegateResult CreateRequestDelegate(
        Delegate handler,
        RequestDelegateFactoryOptions options,
        RequestDelegateMetadataResult? inferredMetadata)
    {
        var builder = options.EndpointBuilder!;
        var mappings = new EndpointErrorMappings(builder);
        if (mappings.FindUnmapped(s_declaredErrors) is { } unmapped)
        {
            builder.Metadata.Add(unmapped);
        }

        mappings.PopulateMetadata(s_declaredErrors, handler.Method, builder);

        // Without response metadata, OpenAPI falls back to the handler's return type, which is the step.
        if (!builder.Metadata.Any(static item => item is IProducesResponseTypeMetadata or IApiResponseMetadataProvider))
        {
            builder.Metadata.Add(new ProducesResponseTypeMetadata(StatusCodes.Status200OK, typeof(void)));
        }

        // The last filter is the innermost one, so the filters of the application see the value of the step.
        builder.FilterFactories.Add((_, next) => context => RunStepAsync(context, next, mappings));
        return RequestDelegateFactory.Create(handler, options, inferredMetadata);
    }
}
