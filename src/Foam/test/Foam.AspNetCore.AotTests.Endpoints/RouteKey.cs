namespace Foam.AspNetCore.AotTests.Endpoints;

internal readonly record struct RouteKey<T>(string Value)
{
    public static bool TryParse(string? text, out RouteKey<T> key)
    {
        key = new RouteKey<T>(text ?? "");
        return text is not null;
    }
}
