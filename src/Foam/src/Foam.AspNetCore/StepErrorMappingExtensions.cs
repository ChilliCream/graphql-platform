using Foam.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;

namespace Microsoft.AspNetCore.Builder;

/// <summary>
/// Maps declared Foam step errors to HTTP results.
/// </summary>
public static class StepErrorMappingExtensions
{
    /// <summary>Maps the error on all Foam endpoints of the application unless a nearer mapping applies.</summary>
    public static WebApplication MapError<TError, TResult>(this WebApplication app, Func<TError, TResult> map)
        where TResult : IResult, IEndpointMetadataProvider
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(map);

        return Add(app, new(app, typeof(TError), error => map((TError)error), TResult.PopulateMetadata));
    }

    /// <summary>Maps the error on all Foam endpoints of the application unless a nearer mapping applies.</summary>
    public static WebApplication MapError<TError>(this WebApplication app, Func<TError, IResult> map)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(map);

        return Add(app, new(app, typeof(TError), error => map((TError)error), null));
    }

    /// <summary>Maps the error on Foam endpoints in the group unless a nearer mapping applies.</summary>
    public static RouteGroupBuilder MapError<TError, TResult>(this RouteGroupBuilder group, Func<TError, TResult> map)
        where TResult : IResult, IEndpointMetadataProvider
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(map);

        return AddConvention(group, new(group, typeof(TError), error => map((TError)error), TResult.PopulateMetadata));
    }

    /// <summary>Maps the error on Foam endpoints in the group unless a nearer mapping applies.</summary>
    public static RouteGroupBuilder MapError<TError>(this RouteGroupBuilder group, Func<TError, IResult> map)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(map);

        return AddConvention(group, new(group, typeof(TError), error => map((TError)error), null));
    }

    /// <summary>Maps the error on this Foam endpoint.</summary>
    public static RouteHandlerBuilder MapError<TError, TResult>(
        this RouteHandlerBuilder route,
        Func<TError, TResult> map)
        where TResult : IResult, IEndpointMetadataProvider
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(map);

        return AddConvention(route, new(route, typeof(TError), error => map((TError)error), TResult.PopulateMetadata));
    }

    /// <summary>Maps the error on this Foam endpoint.</summary>
    public static RouteHandlerBuilder MapError<TError>(this RouteHandlerBuilder route, Func<TError, IResult> map)
    {
        ArgumentNullException.ThrowIfNull(route);
        ArgumentNullException.ThrowIfNull(map);

        return AddConvention(route, new(route, typeof(TError), error => map((TError)error), null));
    }

    private static WebApplication Add(WebApplication app, ErrorMapping mapping)
    {
        ApplicationErrors.For(app.Lifetime).Mappings.Add(mapping);
        UnmappedErrorCheck.Install(app, hasDeclaredErrors: false);
        return app;
    }

    private static TBuilder AddConvention<TBuilder>(TBuilder builder, ErrorMapping mapping)
        where TBuilder : IEndpointConventionBuilder
    {
        builder.Add(endpoint => endpoint.Metadata.Add(mapping));
        return builder;
    }
}
