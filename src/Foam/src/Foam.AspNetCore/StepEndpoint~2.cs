using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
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

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = StepEndpointRouteBuilderExtensions.TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = StepEndpointRouteBuilderExtensions.AotJustification)]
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
            RequestDelegateFactory.InferMetadata,
            CreateRequestDelegate);
        if (s_declaredErrors.Length > 0)
        {
            UnmappedErrorCheck.Install(endpoints, hasDeclaredErrors: true);
        }

        return route;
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

        // The last filter is the innermost one, so the filters of the application see the value of the step.
        builder.FilterFactories.Add((_, next) => context => RunStepAsync(context, next, mappings));
        return RequestDelegateFactory.Create(handler, options, inferredMetadata);
    }
}
