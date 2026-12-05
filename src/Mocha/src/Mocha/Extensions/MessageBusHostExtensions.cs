using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Mocha;

/// <summary>
/// Provides extension methods on <see cref="IHost"/> for configuring how the message bus runtime starts.
/// </summary>
public static class MessageBusHostExtensions
{
    /// <summary>
    /// Sets the mode the message bus runtime is started with. The mode must be set before the host starts.
    /// </summary>
    /// <param name="host">The host that contains the message bus.</param>
    /// <param name="mode">The mode to start the message bus runtime with.</param>
    /// <returns>The host for method chaining.</returns>
    /// <exception cref="InvalidOperationException">Thrown if the message bus of the host has already been started.</exception>
    public static IHost SetMessagingRuntimeMode(this IHost host, MessagingRuntimeMode mode)
    {
        ArgumentNullException.ThrowIfNull(host);

        var options = host.Services.GetRequiredService<IOptions<MessageBusHostOptions>>().Value;

        if (options.IsRuntimeStarted)
        {
            throw ThrowHelper.RuntimeModeCannotBeChangedAfterStart();
        }

        options.RuntimeMode = mode;

        return host;
    }
}
