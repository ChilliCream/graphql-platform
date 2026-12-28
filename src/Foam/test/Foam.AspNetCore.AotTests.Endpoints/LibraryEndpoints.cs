using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using static Foam.AspNetCore.AotTests.Endpoints.Steps;

namespace Foam.AspNetCore.AotTests.Endpoints;

public static class LibraryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/library/constructor", (RouteKey<byte> key) => new WriteLibraryText(key.Value));
        app.MapGet("/library/helper", (RouteKey<short> key) => WriteKey(key));
        MapConditional(app);
        app.MapGet(
            "/library/cast",
            (Func<RouteKey<long>, WriteLibraryText>)((RouteKey<long> key) => WriteLibraryText(key.Value)));
        app.MapGet("/library/null-forgiving", ((RouteKey<uint> key) => WriteLibraryText(key.Value))!);
        app.MapGet(
            "/library/anonymous",
            delegate (RouteKey<ulong> key)
            {
                return WriteLibraryText(key.Value);
            });
        app.MapGet("/library/tagged", (RouteKey<sbyte> key) => WriteLibraryText(key.Value).Tagged());
    }

    private static void MapConditional(IEndpointRouteBuilder? app)
        => app?.MapGet("/library/conditional", (RouteKey<int> key) => WriteLibraryText(key.Value));

    private static WriteLibraryText WriteKey(RouteKey<short> key) => WriteLibraryText(key.Value);

    private static T Tagged<T>(this T step) where T : class => step;
}
