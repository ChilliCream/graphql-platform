using System.Runtime.CompilerServices;
using Confluent.Kafka;
using Microsoft.Extensions.DependencyInjection;

namespace Mocha.Transport.Kafka.Tests.Helpers;

/// <summary>
/// A started message bus with a Kafka transport.
/// </summary>
public sealed class TestBus : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly AsyncServiceScope _scope;

    private TestBus(ServiceProvider provider)
    {
        _provider = provider;
        _scope = provider.CreateAsyncScope();
    }

    public IMessageBus Bus => _scope.ServiceProvider.GetRequiredService<IMessageBus>();

    public MessagingRuntime Runtime => (MessagingRuntime)_provider.GetRequiredService<IMessagingRuntime>();

    public KafkaMessagingTransport Transport => Runtime.Transports.OfType<KafkaMessagingTransport>().Single();

    /// <summary>
    /// The native producer that publishes at the moment.
    /// </summary>
    public IClient Producer => ProducerOf(ClientOf(Transport.Dispatcher));

    public async Task<IReadOnlyList<MessageBusHealthFailure>> CheckHealthAsync()
    {
        var context = new MessageBusHealthContext();

        foreach (var check in Runtime.Services.GetServices<IMessageBusHealthCheck>())
        {
            await check.CheckAsync(context, TestContext.Current.CancellationToken);
        }

        return context.Failures;
    }

    public static async Task<TestBus> StartAsync(
        string bootstrapServers,
        Action<IKafkaMessagingTransportDescriptor>? configureTransport = null,
        Action<IMessageBusHostBuilder>? configureBus = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        var builder = services.AddMessageBus();
        configureBus?.Invoke(builder);
        builder.AddKafka(transport =>
        {
            transport.BootstrapServers(bootstrapServers);
            configureTransport?.Invoke(transport);
        });

        var bus = new TestBus(services.BuildServiceProvider());
        try
        {
            await bus.Runtime.StartAsync(TestContext.Current.CancellationToken);
        }
        catch
        {
            await bus.DisposeAsync();
            throw;
        }

        return bus;
    }

    public async ValueTask DisposeAsync()
    {
        await _scope.DisposeAsync();
        await _provider.DisposeAsync();
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_client")]
    private static extern ref KafkaClient ClientOf(KafkaDispatcher dispatcher);

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "_producer")]
    private static extern ref IProducer<byte[]?, byte[]> ProducerOf(KafkaClient client);
}
