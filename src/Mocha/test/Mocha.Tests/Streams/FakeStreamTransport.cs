using System.Collections.Immutable;
using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Mocha.Middlewares;

namespace Mocha.Tests.Streams;

/// <summary>
/// A transport with stream endpoints and no broker. Tests hand records to its endpoints themselves.
/// </summary>
internal sealed class FakeStreamTransport(Action<FakeStreamTransportDescriptor> configure) : MessagingTransport
{
    private MessagingTopology _topology = null!;

    public override MessagingTopology Topology => _topology;

    protected override MessagingTransportConfiguration CreateConfiguration(IMessagingSetupContext context)
    {
        var descriptor = new FakeStreamTransportDescriptor(context);
        configure(descriptor);
        return descriptor.CreateConfiguration();
    }

    protected override void OnAfterInitialized(IMessagingSetupContext context)
        => _topology = new FakeStreamTopology(this);

    public override bool TryGetDispatchEndpoint(Uri address, [NotNullWhen(true)] out DispatchEndpoint? endpoint)
    {
        endpoint = null;
        return false;
    }

    protected override ReceiveEndpoint CreateReceiveEndpoint() => new FakeStreamEndpoint(this);

    protected override DispatchEndpoint CreateDispatchEndpoint() => throw new NotSupportedException();

    private sealed class FakeStreamTopology(MessagingTransport transport)
        : MessagingTopology(transport, new Uri("fake:///"));
}

internal sealed class FakeStreamTransportConfiguration : MessagingTransportConfiguration;

internal sealed class FakeStreamTransportDescriptor : MessagingTransportDescriptor<FakeStreamTransportConfiguration>
{
    public FakeStreamTransportDescriptor(IMessagingSetupContext context) : base(context)
    {
        Configuration = new FakeStreamTransportConfiguration
        {
            Name = "fake",
            Schema = "fake",
            RoutingStrategyFactory = static _ => new FakeStreamRoutingStrategy()
        };
    }

    protected internal override FakeStreamTransportConfiguration Configuration { get; protected set; }

    public FakeStreamTransportDescriptor Stream(
        string name,
        string group,
        Action<StreamEndpointConfiguration> configure)
    {
        var stream = new StreamEndpointConfiguration
        {
            Name = name + "/" + group,
            StreamName = name,
            Group = group
        };
        configure(stream);
        Configuration.ReceiveEndpoints.Add(stream);

        return this;
    }

    public FakeStreamTransportConfiguration CreateConfiguration() => Configuration;
}

internal sealed class FakeStreamRoutingStrategy : RoutingStrategy<FakeStreamTransport>
{
    internal override bool BindsHandlers => false;

    public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        OutboundRoute route)
        => null;

    public override DispatchEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        Uri address)
        => null;

    public override ReceiveEndpointConfiguration? CreateEndpointConfiguration(
        IMessagingConfigurationContext context,
        InboundRoute route)
        => null;

    protected override void DiscoverReplyEndpoints(IMessagingSetupContext context)
    {
    }

    protected override void DiscoverImplicitEndpoints(IMessagingSetupContext context)
    {
    }
}

/// <summary>
/// A record of the fake stream. A record with a message type identity has a JSON body, and a record
/// without a body is a tombstone.
/// </summary>
internal sealed record FakeRecord(int Partition, long Offset, byte[]? Body)
{
    public byte[]? Key { get; init; }

    public string? MessageType { get; init; }

    public ImmutableArray<string>? EnclosedMessageTypes { get; init; }

    public string? ContentType { get; init; } = "application/json";

    public string? MessageId { get; init; }

    public DateTimeOffset? DeliverBy { get; init; }
}

internal sealed class FakeStreamEndpoint(FakeStreamTransport transport)
    : StreamEndpoint<FakeRecord>(transport)
{
    public ILogger EndpointLogger => Logger;

    public override string MessagingSystem => "fake";

    public ValueTask<bool> RunAsync(FakeRecord record, CancellationToken cancellationToken)
        => ProcessAsync(record, batch: null, cancellationToken);

    public ValueTask<bool> RunAsync(
        FakeRecord record,
        StreamBatch? batch,
        CancellationToken cancellationToken)
        => ProcessAsync(record, batch, cancellationToken);

    /// <summary>
    /// The number of times the type of a raw record was asked for.
    /// </summary>
    public int ResolvedRecords { get; private set; }

    public override MessageType? ResolveMessageType(FakeRecord record)
    {
        ResolvedRecords++;

        return ResolveMessageType(
            record.MessageType,
            record.EnclosedMessageTypes,
            IsTombstone(record));
    }

    protected override ValueTask OnStartAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
        => default;

    protected override ValueTask OnStopAsync(
        IMessagingRuntimeContext context,
        CancellationToken cancellationToken)
        => default;

    protected override bool IsTombstone(FakeRecord record) => record.Body is null;

    protected override void ConfigureContext(ReceiveContext context, FakeRecord record)
    {
        context.SetEnvelope(
            new MessageEnvelope
            {
                MessageId = record.MessageId ?? $"{StreamName}/{record.Partition}/{record.Offset}",
                ContentType = IsTombstone(record) ? MessageContentType.Tombstone.Value : record.ContentType,
                MessageType = record.MessageType,
                EnclosedMessageTypes = record.EnclosedMessageTypes,
                DeliverBy = record.DeliverBy,
                Body = record.Body ?? record.Key
            });
        context.Features
            .GetOrSet<StreamRecordFeature>()
            .Set(StreamName, Group, record.Partition, record.Offset, key: null, timestamp: null);
    }
}

/// <summary>
/// A built message bus with a fake stream transport.
/// </summary>
internal sealed class FakeStreamBus : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private FakeStreamBus(ServiceProvider provider)
    {
        _provider = provider;
    }

    public MessagingRuntime Runtime => (MessagingRuntime)_provider.GetRequiredService<IMessagingRuntime>();

    public FakeStreamTransport Transport => Runtime.Transports.OfType<FakeStreamTransport>().Single();

    public FakeStreamEndpoint Endpoint => Transport.ReceiveEndpoints.OfType<FakeStreamEndpoint>().Single();

    /// <summary>
    /// Builds the bus and starts it.
    /// </summary>
    public static async Task<FakeStreamBus> StartAsync(
        Action<FakeStreamTransportDescriptor> configureTransport,
        Action<IMessageBusHostBuilder>? configureBus = null,
        Action<IServiceCollection>? configureServices = null,
        Action<IMessageBusHostBuilder>? configureLaterTransports = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        configureServices?.Invoke(services);
        var builder = services.AddMessageBus();
        configureBus?.Invoke(builder);
        builder.ConfigureMessageBus(b => b.AddTransport(new FakeStreamTransport(configureTransport)));
        configureLaterTransports?.Invoke(builder);

        var bus = new FakeStreamBus(services.BuildServiceProvider());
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

    /// <summary>
    /// Creates the record that carries a message.
    /// </summary>
    public FakeRecord CreateRecord<TMessage>(TMessage message, long offset = 0, int partition = 0)
        => new(partition, offset, JsonSerializer.SerializeToUtf8Bytes(message))
        {
            MessageType = Runtime.Messages.GetMessageType(typeof(TMessage))!.Identity
        };

    /// <summary>
    /// Creates the record that deletes a key of a message type.
    /// </summary>
    public FakeRecord CreateTombstoneRecord<TMessage>(byte[] key)
    {
        var messageType = Runtime.Messages.GetMessageType(typeof(TMessage))!;

        return new(0, 0, Body: null)
        {
            Key = key,
            MessageType = messageType.Identity,
            EnclosedMessageTypes = messageType.EnclosedMessageIdentities
        };
    }

    public AsyncServiceScope CreateScope() => _provider.CreateAsyncScope();

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
