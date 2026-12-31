namespace Mocha.Testing;

internal static partial class ThrowHelper
{
    public static InvalidOperationException MessageBusAlreadyRunning()
        => new(
            "The message bus of this host is already running. Call harness.StartAsync once, "
            + "and only for a bare\nservice container. A real host starts the bus itself.");
}
