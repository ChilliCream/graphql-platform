using System.Reflection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Foam.AspNetCore;

internal sealed class EndpointErrorMappings(EndpointBuilder endpoint)
{
    private readonly string _endpoint = GetEndpointName(endpoint);

    private readonly ErrorMapping[][] _levels = ApplicationErrors
        .For(endpoint.ApplicationServices.GetRequiredService<IHostApplicationLifetime>())
        .Mappings.Concat(endpoint.Metadata.OfType<ErrorMapping>())
        .GroupBy(static mapping => mapping.Level, ReferenceEqualityComparer.Instance)
        .Reverse()
        .Select(static level => level.Reverse().ToArray())
        .ToArray();

    public UnmappedEndpointErrors? FindUnmapped(Type[] errors)
    {
        var missing = errors.Where(error => Find(error) is null).ToArray();
        return missing.Length == 0 ? null : new(_endpoint, missing);
    }

    public IResult Map(Failure failure)
    {
        var value = failure.Value;
        // A value can implement its declared interface dynamically without listing it on its runtime type.
        var mapping = Find(value.GetType()) ?? Find(failure.Type);

        return mapping is null
            ? throw ThrowHelper.UnmappedErrors([new(_endpoint, [failure.Type])])
            : mapping.Map(value);
    }

    public void PopulateMetadata(Type[] declaredErrors, MethodInfo handler, EndpointBuilder builder)
    {
        if (declaredErrors.Length == 0)
        {
            return;
        }

        var types = declaredErrors.Concat(
            _levels
                .SelectMany(static level => level)
                .Select(static mapping => mapping.ErrorType)
                .Where(type => declaredErrors.Any(error => error.IsAssignableFrom(type))));

        foreach (var mapping in types.Distinct().Select(Find).OfType<ErrorMapping>().Distinct())
        {
            mapping.PopulateMetadata?.Invoke(handler, builder);
        }
    }

    private ErrorMapping? Find(Type type)
    {
        foreach (var level in _levels)
        {
            foreach (var candidate in level)
            {
                if (candidate.ErrorType.IsAssignableFrom(type)
                    && !level.Any(other =>
                        other.ErrorType != candidate.ErrorType
                        && candidate.ErrorType.IsAssignableFrom(other.ErrorType)
                        && other.ErrorType.IsAssignableFrom(type)
                    ))
                {
                    return candidate;
                }
            }
        }

        return null;
    }

    private static string GetEndpointName(EndpointBuilder endpoint)
    {
        if (endpoint is RouteEndpointBuilder { RoutePattern.RawText: { } pattern }
            && endpoint.Metadata.OfType<IHttpMethodMetadata>().LastOrDefault() is { } methods)
        {
            return $"{string.Join(", ", methods.HttpMethods)} {pattern}";
        }

        return endpoint.DisplayName ?? "Unnamed endpoint";
    }
}
