using Confluent.Kafka;

namespace Mocha.Transport.Kafka;

internal sealed class KafkaMessagingTransportDescriptor
    : MessagingTransportDescriptor<KafkaTransportConfiguration>
    , IKafkaMessagingTransportDescriptor
{
    private readonly List<KafkaTopicTopologyDescriptor> _topics = [];
    private readonly List<KafkaStreamDescriptor> _streams = [];

    public KafkaMessagingTransportDescriptor(IMessagingSetupContext context) : base(context)
    {
        Configuration = new KafkaTransportConfiguration();
    }

    protected internal override KafkaTransportConfiguration Configuration { get; protected set; }

    public new IKafkaMessagingTransportDescriptor ModifyOptions(Action<TransportOptions> configure)
    {
        base.ModifyOptions(configure);
        return this;
    }

    public new IKafkaMessagingTransportDescriptor Schema(string schema)
    {
        base.Schema(schema);
        return this;
    }

    public new IKafkaMessagingTransportDescriptor BindImplicitly()
    {
        base.BindImplicitly();
        return this;
    }

    public new IKafkaMessagingTransportDescriptor BindExplicitly()
    {
        base.BindExplicitly();
        return this;
    }

    public new IKafkaMessagingTransportDescriptor Name(string name)
    {
        base.Name(name);
        return this;
    }

    public new IKafkaMessagingTransportDescriptor AddConvention(IConvention convention)
    {
        base.AddConvention(convention);
        return this;
    }

    public new IKafkaMessagingTransportDescriptor IsDefaultTransport()
    {
        base.IsDefaultTransport();
        return this;
    }

    public new IKafkaMessagingTransportDescriptor UseRoutingStrategy(Func<IServiceProvider, RoutingStrategy> factory)
    {
        base.UseRoutingStrategy(factory);
        return this;
    }

    public new IKafkaMessagingTransportDescriptor UseDispatch(
        DispatchMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null)
    {
        base.UseDispatch(configuration, before, after);
        return this;
    }

    public new IKafkaMessagingTransportDescriptor UseReceive(
        ReceiveMiddlewareConfiguration configuration,
        string? before = null,
        string? after = null)
    {
        base.UseReceive(configuration, before, after);
        return this;
    }

    public IKafkaMessagingTransportDescriptor BootstrapServers(string bootstrapServers)
    {
        Configuration.BootstrapServers = bootstrapServers;
        return this;
    }

    public IKafkaMessagingTransportDescriptor ConfigureProducer(Action<ProducerConfig> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        Configuration.ProducerConfigurations.Add(configure);
        return this;
    }

    public IKafkaMessagingTransportDescriptor ConfigureConsumer(Action<ConsumerConfig> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);

        Configuration.ConsumerConfigurations.Add(configure);
        return this;
    }

    public IKafkaMessagingTransportDescriptor AutoProvision(bool autoProvision = true)
    {
        Configuration.AutoProvision = autoProvision;
        return this;
    }

    public IKafkaTopicTopologyDescriptor DeclareTopic(string name)
    {
        KafkaTopicName.EnsureValid(name);

        var topic = _topics.FirstOrDefault(t => t.Extend().Configuration.Name == name);
        if (topic is null)
        {
            topic = new KafkaTopicTopologyDescriptor(Context, name);
            _topics.Add(topic);
        }

        return topic;
    }

    public IKafkaStreamDescriptor Stream(string name, string group)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw ThrowHelper.StreamNameRequired();
        }

        if (string.IsNullOrWhiteSpace(group))
        {
            throw ThrowHelper.StreamGroupRequired(name);
        }

        KafkaTopicName.EnsureValid(name);

        var stream = new KafkaStreamDescriptor(name, group);
        _streams.Add(stream);

        return stream;
    }

    public KafkaTransportConfiguration CreateConfiguration()
    {
        Configuration.Topics = _topics.ConvertAll(t => t.CreateConfiguration());
        Configuration.ReceiveEndpoints = [.. _streams.Select(s => s.CreateConfiguration())];
        return Configuration;
    }
}
