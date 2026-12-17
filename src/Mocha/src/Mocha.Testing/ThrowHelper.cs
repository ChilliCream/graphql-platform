namespace Mocha.Testing;

internal static class ThrowHelper
{
    public static InvalidOperationException MissingResponse(Type request, Type response)
        => new($"No response configured for {request.Name}. "
            + $"Call Respond<{request.Name}, {response.Name}> before making the request.");

    public static InvalidOperationException MissingAcknowledgement(Type request)
        => new($"No acknowledgement configured for {request.Name}. "
            + $"Call Acknowledge<{request.Name}> before making the request.");
}
