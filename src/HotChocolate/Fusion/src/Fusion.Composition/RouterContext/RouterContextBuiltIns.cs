namespace HotChocolate.Fusion.RouterContext;

internal static class RouterContextBuiltIns
{
    public const string RootName = "fusion__RouterContext";

    public const string DefaultSourceText =
        $$"""
        input {{RootName}} @routerContext {
          http: HttpContext @fromHttpContext
        }

        input HttpContext {
          request: HttpRequest
        }

        input HttpRequest {
          headers: HttpHeaders
        }

        scalar HttpHeaders
        """;
}
