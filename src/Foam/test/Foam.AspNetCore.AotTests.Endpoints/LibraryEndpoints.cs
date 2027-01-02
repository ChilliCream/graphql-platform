using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
namespace Foam.AspNetCore.AotTests.Endpoints;

public static class LibraryEndpoints
{
    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapGet("/library/constructor", (RouteKey<byte> key) => new Responses.WriteLibraryText(key.Value));
        app.MapGet("/library/helper", (RouteKey<short> key) => WriteKey(key));
        MapConditional(app);
        app.MapGet(
            "/library/cast",
            (Func<RouteKey<long>, Responses.WriteLibraryText>)(
                (RouteKey<long> key) => Responses.WriteLibraryText(key.Value)));
        app.MapGet("/library/null-forgiving", ((RouteKey<uint> key) => Responses.WriteLibraryText(key.Value))!);
        app.MapGet(
            "/library/anonymous",
            delegate (RouteKey<ulong> key)
            {
                return Responses.WriteLibraryText(key.Value);
            });
        app.MapGet("/library/tagged", (RouteKey<sbyte> key) => Responses.WriteLibraryText(key.Value).Tagged());
    }

    private static void MapConditional(IEndpointRouteBuilder? app)
        => app?.MapGet("/library/conditional", (RouteKey<int> key) => Responses.WriteLibraryText(key.Value));

    private static Responses.WriteLibraryText WriteKey(RouteKey<short> key) => Responses.WriteLibraryText(key.Value);

    private static T Tagged<T>(this T step) where T : class => step;
}
