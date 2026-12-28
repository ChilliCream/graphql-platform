using System.Diagnostics.CodeAnalysis;
using Foam;
using Foam.AspNetCore;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace Microsoft.AspNetCore.Builder;

public static partial class StepEndpointRouteBuilderExtensions
{
    /// <summary>
    /// Maps DELETE requests that match the pattern to the step that the handler returns.
    /// </summary>
    /// <typeparam name="T">The type of the value that the step produces.</typeparam>
    /// <typeparam name="TError">The declared errors of the step.</typeparam>
    /// <param name="endpoints">The route builder to add the endpoint to.</param>
    /// <param name="pattern">The route pattern.</param>
    /// <param name="handler">
    /// Returns the step to run. ASP.NET Core binds its parameters as it does for any route handler.
    /// </param>
    /// <returns>A builder to customize the endpoint further.</returns>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T3, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, T3, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T3, T4, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, T3, T4, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T3, T4, T5, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, T3, T4, T5, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T3, T4, T5, T6, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, T3, T4, T5, T6, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T3, T4, T5, T6, T7, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, T3, T4, T5, T6, T7, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);

    /// <inheritdoc cref="MapDelete{T, TError}(IEndpointRouteBuilder, string, Func{IStep{T, TError}})"/>
    [UnconditionalSuppressMessage("Trimming", "IL2026", Justification = TrimJustification)]
    [UnconditionalSuppressMessage("AOT", "IL3050", Justification = AotJustification)]
    public static RouteHandlerBuilder MapDelete<T1, T2, T3, T4, T5, T6, T7, T8, T, TError>(
        this IEndpointRouteBuilder endpoints,
        [StringSyntax("Route")] string pattern,
        Func<T1, T2, T3, T4, T5, T6, T7, T8, IStep<T, TError>> handler)
        => StepEndpoint<T, TError>.Map(endpoints, pattern, handler, HttpMethods.Delete);
}
