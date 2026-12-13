namespace HotChocolate.Fusion.RouterContext;

internal static class RouterContextBuiltIns
{
    public const string DefaultSourceText =
        """
        input RouterContext @routerContext {
          http: HttpContext @fromHttpContext
        }

        input HttpContext @routerContext {
          request: HttpRequest
        }

        input HttpRequest @routerContext {
          headers: HttpHeaders
        }

        scalar HttpHeaders
        """;
}
