using RabbitMQ.Client;

namespace HotChocolate.Subscriptions.RabbitMQ;

internal interface IRabbitMQConnection
{
    Task<IChannel> GetChannelAsync(CancellationToken cancellationToken);

    Task<IChannel> CreateChannelAsync(CancellationToken cancellationToken);
}
