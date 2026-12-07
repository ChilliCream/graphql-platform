namespace HotChocolate.Adapters.OpenApi;

internal static class OpenApiHttpMethods
{
    public static bool IsValid(string httpMethod)
        => httpMethod is "GET" or "POST" or "PUT" or "PATCH" or "DELETE";
}
