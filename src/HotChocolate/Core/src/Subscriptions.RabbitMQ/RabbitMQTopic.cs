using System.Diagnostics;
using System.Text;
using RabbitMQ.Client;
using HotChocolate.Subscriptions.Diagnostics;
using RabbitMQ.Client.Events;
using static HotChocolate.Subscriptions.RabbitMQ.Properties.RabbitMQResources;

namespace HotChocolate.Subscriptions.RabbitMQ;

internal sealed class RabbitMQTopic<TMessage> : DefaultTopic<TMessage>
{
    private readonly IRabbitMQConnection _connection;
    private readonly IMessageSerializer _serializer;
    private readonly RabbitMQSubscriptionOptions _rabbitMqSubscriptionOptions;

    public RabbitMQTopic(
        string name,
        IRabbitMQConnection connection,
        IMessageSerializer serializer,
        int capacity,
        TopicBufferFullMode fullMode,
        RabbitMQSubscriptionOptions rabbitMqSubscriptionOptions,
        ISubscriptionDiagnosticEvents diagnosticEvents)
        : base(name, capacity, fullMode, diagnosticEvents)
    {
        _connection = connection ?? throw new ArgumentNullException(nameof(connection));
        _serializer = serializer ?? throw new ArgumentNullException(nameof(serializer));
        _rabbitMqSubscriptionOptions = rabbitMqSubscriptionOptions ?? throw new ArgumentNullException(nameof(rabbitMqSubscriptionOptions));
    }

    protected override async ValueTask<IAsyncDisposable> OnConnectAsync(CancellationToken cancellationToken)
    {
        // We ensure that the processing is not started before the context is fully initialized.
        Debug.Assert(_connection != null);
        Debug.Assert(_serializer != null);

        var channel = await _connection.CreateChannelAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            var queueName = string.IsNullOrEmpty(_rabbitMqSubscriptionOptions.QueuePrefix)
                ? string.Empty // use server-generated name
                : _rabbitMqSubscriptionOptions.QueuePrefix + Guid.NewGuid();

            await channel.ExchangeDeclareAsync(
                exchange: Name,
                type: ExchangeType.Fanout,
                durable: true,
                autoDelete: false,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            var queue = await channel.QueueDeclareAsync(
                queue: queueName,
                durable: true,
                exclusive: true,
                autoDelete: true,
                cancellationToken: cancellationToken).ConfigureAwait(false);
            await channel.QueueBindAsync(
                queue: queue.QueueName,
                exchange: Name,
                routingKey: string.Empty,
                cancellationToken: cancellationToken).ConfigureAwait(false);

            var consumer = new AsyncEventingBasicConsumer(channel);
            consumer.ReceivedAsync += async (_, args) =>
            {
                try
                {
                    var serializedMessage = Encoding.UTF8.GetString(args.Body.Span);
                    DispatchMessage(_serializer, serializedMessage);
                }
                finally
                {
                    await channel.BasicAckAsync(
                        deliveryTag: args.DeliveryTag,
                        multiple: false,
                        cancellationToken: CancellationToken.None).ConfigureAwait(false);
                }
            };

            await channel.BasicConsumeAsync(
                queue.QueueName,
                autoAck: false,
                consumerTag: string.Empty,
                noLocal: false,
                exclusive: true,
                arguments: null,
                consumer,
                cancellationToken).ConfigureAwait(false);

            DiagnosticEvents.ProviderTopicInfo(Name, RabbitMQTopic_ConnectAsync_SubscribedToRabbitMQ);

            return new Subscription(async () =>
            {
                try
                {
                    if (channel.IsOpen && consumer.ConsumerTags.FirstOrDefault() is { } consumerTag)
                    {
                        await channel.BasicCancelAsync(
                            consumerTag,
                            noWait: false,
                            CancellationToken.None).ConfigureAwait(false);
                    }
                }
                finally
                {
                    await channel.DisposeAsync().ConfigureAwait(false);
                }

                DiagnosticEvents.ProviderTopicInfo(Name, Subscription_UnsubscribedFromRabbitMQ);
            });
        }
        catch
        {
            await channel.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private sealed class Subscription : IAsyncDisposable
    {
        private readonly Func<Task> _unsubscribe;
        private bool _disposed;

        public Subscription(Func<Task> unsubscribe)
        {
            _unsubscribe = unsubscribe;
        }

        public async ValueTask DisposeAsync()
        {
            if (_disposed)
            {
                return;
            }

            await _unsubscribe().ConfigureAwait(false);
            _disposed = true;
        }
    }
}
