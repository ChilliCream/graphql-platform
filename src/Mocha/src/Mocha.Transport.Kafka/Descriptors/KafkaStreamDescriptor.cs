namespace Mocha.Transport.Kafka;

internal sealed class KafkaStreamDescriptor : IKafkaStreamDescriptor
{
    private readonly StreamEndpointConfiguration _configuration;

    public KafkaStreamDescriptor(string topic, string group)
    {
        _configuration = new StreamEndpointConfiguration
        {
            Name = topic + "/" + group,
            StreamName = topic,
            Group = group
        };
    }

    public IKafkaStreamDescriptor Handler<THandler>() where THandler : class, IHandler
    {
        _configuration.ConsumerIdentities.Add(typeof(THandler));
        return this;
    }

    public IKafkaStreamDescriptor Consumer<TConsumer>() where TConsumer : class, IConsumer
    {
        _configuration.ConsumerIdentities.Add(typeof(TConsumer));
        return this;
    }

    public IKafkaStreamDescriptor DefaultMessageType<TMessage>() where TMessage : notnull
    {
        _configuration.DefaultMessageType = typeof(TMessage);
        return this;
    }

    public IKafkaStreamDescriptor StartFrom(StreamPosition position)
    {
        ArgumentNullException.ThrowIfNull(position);

        _configuration.StartFrom = position;
        return this;
    }

    public IKafkaStreamDescriptor MaxConcurrency(int maxConcurrency)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);

        _configuration.MaxConcurrency = maxConcurrency;
        return this;
    }

    public IKafkaStreamDescriptor OnFailure(Action<IStreamFailureDescriptor> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        configure(new StreamFailureDescriptor(_configuration));
        return this;
    }

    public StreamEndpointConfiguration CreateConfiguration() => _configuration;
}
