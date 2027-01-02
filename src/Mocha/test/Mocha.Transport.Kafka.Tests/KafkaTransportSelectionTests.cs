using Microsoft.Extensions.DependencyInjection;
using Mocha.Transport.InMemory;
using Mocha.Transport.Kafka.Tests.Helpers;

namespace Mocha.Transport.Kafka.Tests;

public sealed class KafkaTransportSelectionTests(KafkaFixture kafka)
{
    private static CancellationToken TestToken => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PublishAsync_Should_ReachHandler_When_RouteHasNoDestination(
        bool kafkaFirst,
        bool kafkaIsDefault)
    {
        // arrange
        await using var app = await StartAsync(
            kafkaFirst,
            kafkaIsDefault,
            builder =>
            {
                builder.AddEventHandler<SelectionEventHandler>();
                builder.AddMessage<SelectionEvent>(m => m.Publish(_ => { }));
            });

        // act
        await app.Bus.PublishAsync(new SelectionEvent("published"), TestToken);

        // assert
        Assert.Equal("published", await app.ReceiveAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SendAsync_Should_ReachHandler_When_RouteHasNoDestination(bool kafkaFirst)
    {
        // arrange
        await using var app = await StartAsync(
            kafkaFirst,
            kafkaIsDefault: false,
            builder =>
            {
                builder.AddRequestHandler<SelectionCommandHandler>();
                builder.AddMessage<SelectionCommand>(m => m.Send(_ => { }));
            });

        // act
        await app.Bus.SendAsync(new SelectionCommand("sent"), TestToken);

        // assert
        Assert.Equal("sent", await app.ReceiveAsync());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task GetPublishEndpoint_Should_UseHandlerTransport_When_HandlerIsBoundExplicitly(
        bool kafkaFirst,
        bool declareRoute)
    {
        // arrange
        await using var app = await StartAsync(
            kafkaFirst,
            kafkaIsDefault: false,
            builder =>
            {
                builder.AddEventHandler<SelectionEventHandler>();
                if (declareRoute)
                {
                    builder.AddMessage<SelectionEvent>(m => m.Publish(_ => { }));
                }
            },
            inMemory =>
            {
                inMemory.BindExplicitly();
                inMemory.Endpoint("selection").Handler<SelectionEventHandler>();
            });

        // act
        var endpoint = app.Runtime.GetPublishEndpoint(app.Runtime.GetMessageType(typeof(SelectionEvent)));

        // assert
        Assert.IsType<InMemoryMessagingTransport>(endpoint.Transport);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PublishAsync_Should_WriteToKafka_When_RouteNamesKafkaTopic(bool kafkaFirst)
    {
        // arrange
        var topic = KafkaFixture.CreateTopicName();
        await using var app = await StartAsync(
            kafkaFirst,
            kafkaIsDefault: false,
            builder =>
            {
                builder.AddEventHandler<SelectionEventHandler>();
                builder.AddMessage<SelectionEvent>(m => m.Publish(route => route.ToKafkaTopic(topic)));
            });

        // act
        await app.Bus.PublishAsync(new SelectionEvent("to-kafka"), TestToken);

        // assert
        Assert.Single(kafka.Consume(topic, 1));
    }

    private async Task<App> StartAsync(
        bool kafkaFirst,
        bool kafkaIsDefault,
        Action<IMessageBusHostBuilder> configure,
        Action<IInMemoryMessagingTransportDescriptor>? configureInMemory = null)
    {
        var received = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(received);
        var builder = services.AddMessageBus();
        configure(builder);

        if (!kafkaFirst)
        {
            builder.AddInMemory(transport => configureInMemory?.Invoke(transport));
        }

        builder.AddKafka(transport =>
        {
            transport.BootstrapServers(kafka.BootstrapServers);
            if (kafkaIsDefault)
            {
                transport.IsDefaultTransport();
            }
        });

        if (kafkaFirst)
        {
            builder.AddInMemory(transport => configureInMemory?.Invoke(transport));
        }

        var app = new App(services.BuildServiceProvider(), received);
        try
        {
            await app.Runtime.StartAsync(TestToken);
        }
        catch
        {
            await app.DisposeAsync();
            throw;
        }

        return app;
    }

    private sealed class App(ServiceProvider provider, TaskCompletionSource<string> received) : IAsyncDisposable
    {
        private readonly AsyncServiceScope _scope = provider.CreateAsyncScope();

        public MessagingRuntime Runtime => (MessagingRuntime)provider.GetRequiredService<IMessagingRuntime>();

        public IMessageBus Bus => _scope.ServiceProvider.GetRequiredService<IMessageBus>();

        public Task<string> ReceiveAsync() => received.Task.WaitAsync(TimeSpan.FromSeconds(10), TestToken);

        public async ValueTask DisposeAsync()
        {
            await _scope.DisposeAsync();
            await provider.DisposeAsync();
        }
    }

    public sealed record SelectionEvent(string Text);

    public sealed record SelectionCommand(string Text);

    public sealed class SelectionEventHandler(TaskCompletionSource<string> received)
        : IEventHandler<SelectionEvent>
    {
        public ValueTask HandleAsync(SelectionEvent message, CancellationToken cancellationToken)
        {
            received.TrySetResult(message.Text);
            return default;
        }
    }

    public sealed class SelectionCommandHandler(TaskCompletionSource<string> received)
        : IEventRequestHandler<SelectionCommand>
    {
        public ValueTask HandleAsync(SelectionCommand request, CancellationToken cancellationToken)
        {
            received.TrySetResult(request.Text);
            return default;
        }
    }
}
