using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Mocha.Transport.InMemory;

namespace Mocha.Testing;

/// <summary>Executes one scoped consumer with a typed context and a recording bus.</summary>
public static class ConsumerTester
{
    /// <summary>
    /// Invokes the registered consumer pipeline with a parsed message and optional wire metadata.
    /// No transport workers are started.
    /// </summary>
    public static async Task<TestMessageBus> ExecuteAsync<TConsumer, TMessage>(
        TMessage message,
        MessageInput? input = null,
        Action<IServiceCollection>? configureServices = null,
        CancellationToken cancellationToken = default)
        where TConsumer : class, IConsumer<TMessage>
        where TMessage : notnull
    {
        ArgumentNullException.ThrowIfNull(message);
        cancellationToken.ThrowIfCancellationRequested();
        var services = new ServiceCollection();
        configureServices?.Invoke(services);
        services.TryAddScoped<TConsumer>();
        services.AddMessageBus().AddInMemory().AddConsumer(ConsumerFactory.Consume<TConsumer, TMessage>);
        services.AddTestMessageBus();

        var provider = services.BuildServiceProvider(validateScopes: true);
        await using var lifetime = provider.ConfigureAwait(false);
        var runtime = provider.GetRequiredService<IMessagingRuntime>();
        var consumer = runtime.Consumers.Single(c => c.Identity == typeof(TConsumer));
        var route = runtime.Router.GetInboundByConsumer(consumer).Single();
        var context = (input ?? new MessageInput()).CreateContext(
            provider, route.Endpoint!, runtime, message, cancellationToken);
        await consumer.ProcessAsync(context).ConfigureAwait(false);
        return provider.GetRequiredService<TestMessageBus>();
    }
}
