using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Kafka;

/// <summary>
/// Extension methods for registering the Kafka messaging transport on an <see cref="IMessageBusHostBuilder"/>.
/// </summary>
public static class MessageBusBuilderExtensions
{
    /// <summary>
    /// Adds a Kafka messaging transport to the message bus.
    /// </summary>
    /// <param name="busBuilder">The message bus host builder to extend.</param>
    /// <param name="configure">A delegate that configures the Kafka transport descriptor.</param>
    /// <returns>The builder for method chaining.</returns>
    public static IMessageBusHostBuilder AddKafka(
        this IMessageBusHostBuilder busBuilder,
        Action<IKafkaMessagingTransportDescriptor> configure)
    {
        var transport = new KafkaMessagingTransport(configure);

        busBuilder.ConfigureMessageBus(b =>
            b.AddTransport(transport)
                .ConfigureServices(services =>
                {
                    services.AddSingleton<IMessageBusHealthCheck>(new TransportStartedHealthCheck(transport));
                    services.AddSingleton<IMessageBusHealthCheck>(new KafkaDispatcherHealthCheck(transport));
                    services.AddSingleton<IMessageBusHealthCheck>(new KafkaStreamHealthCheck(transport));
                }));

        return busBuilder;
    }
}
