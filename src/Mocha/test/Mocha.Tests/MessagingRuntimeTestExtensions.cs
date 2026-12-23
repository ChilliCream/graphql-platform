using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Tests;

internal static class MessagingRuntimeTestExtensions
{
    public static MessagingRuntime GetMessagingRuntime(this IServiceProvider provider)
        => (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();

    public static (ReceiveEndpointKind Kind, bool IsStarted)[] GetEndpointStates(
        this IEnumerable<ReceiveEndpoint> endpoints)
        => endpoints
            .OrderBy(endpoint => endpoint.Kind)
            .Select(endpoint => (endpoint.Kind, endpoint.IsStarted))
            .ToArray();

    public static ReceiveEndpointKind[] GetStartedEndpointKinds(this IEnumerable<ReceiveEndpoint> endpoints)
        => endpoints
            .Where(endpoint => endpoint.IsStarted)
            .Select(endpoint => endpoint.Kind)
            .ToArray();
}
