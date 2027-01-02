using System.Collections.Immutable;
using System.Globalization;
using RabbitMQ.Client;

namespace Mocha.Transport.RabbitMQ;

/// <summary>
/// Represents a RabbitMQ queue entity with its configuration.
/// </summary>
public sealed class RabbitMQQueue : TopologyResource<RabbitMQQueueConfiguration>, IRabbitMQResource
{
    private ImmutableArray<RabbitMQBinding> _bindings = [];

    /// <summary>
    /// Gets the name of this queue as declared in RabbitMQ.
    /// </summary>
    public string Name { get; private set; } = null!;

    /// <summary>
    /// Gets the cached string representation of the queue name, optimized for repeated use in publish operations.
    /// </summary>
    public CachedString CachedName { get; private set; } = null!;

    /// <summary>
    /// Gets the bindings attached to this queue from source exchanges.
    /// </summary>
    public ImmutableArray<RabbitMQBinding> Bindings => _bindings;

    /// <summary>
    /// Gets a value indicating whether this queue is automatically provisioned during topology setup.
    /// When <c>null</c>, the transport-level default is used.
    /// </summary>
    public bool? AutoProvision { get; private set; }

    /// <summary>
    /// Gets a value indicating whether this queue survives broker restarts.
    /// </summary>
    public bool Durable { get; private set; }

    /// <summary>
    /// Gets a value indicating whether this queue is exclusive to the connection that created it.
    /// </summary>
    public bool Exclusive { get; private set; }

    /// <summary>
    /// Gets a value indicating whether this queue is automatically deleted when no longer in use.
    /// </summary>
    public bool AutoDelete { get; private set; }

    /// <summary>
    /// Gets the additional queue arguments for advanced configuration (e.g., x-message-ttl, x-max-length).
    /// </summary>
    public ImmutableDictionary<string, object?> Arguments { get; private set; } = [];

    /// <summary>
    /// Gets a value indicating whether the arguments set a delivery limit on this queue. A negative value,
    /// such as <c>-1</c>, means no limit.
    /// </summary>
    internal bool HasDeliveryLimit
        => Arguments.TryGetValue("x-delivery-limit", out var limit)
            && limit is sbyte or byte or short or ushort or int or uint or long
            && Convert.ToInt64(limit, CultureInfo.InvariantCulture) >= 0;

    protected override void OnInitialize(RabbitMQQueueConfiguration configuration)
    {
        Name = configuration.Name!;
        CachedName = new CachedString(Name);
        Durable = configuration.Durable ?? true;
        Exclusive = configuration.Exclusive ?? false;
        AutoDelete = configuration.AutoDelete ?? false;
        Arguments = configuration.Arguments?.ToImmutableDictionary(kv => kv.Key, kv => (object?)kv.Value)
            ?? [];
        AutoProvision = configuration.AutoProvision;
    }

    protected override void OnComplete(RabbitMQQueueConfiguration configuration)
    {
        Address = CreateAddress(Topology.Address, configuration.Name!);
    }

    /// <summary>
    /// Gets the address of a queue of a topology, whether the topology knows the queue or not.
    /// </summary>
    internal static Uri CreateAddress(Uri topologyAddress, string name)
    {
        var address = new UriBuilder(topologyAddress);
        address.Path = Path.Combine(address.Path, "q", name);
        return address.Uri;
    }

    internal void AddBinding(RabbitMQBinding binding)
    {
        ImmutableInterlocked.Update(ref _bindings, (current) => current.Add(binding));
    }

    /// <summary>
    /// Marks this queue as auto-delete and sets the queue expiry after which the broker removes it
    /// when it has no consumers.
    /// </summary>
    internal void MarkTemporary(TimeSpan expiry)
    {
        AutoDelete = true;
        Arguments = Arguments.SetItem("x-expires", (int)expiry.TotalMilliseconds);
    }

    /// <summary>
    /// Marks this queue as not auto-delete, and makes the broker delete it once it has been unused for
    /// <paramref name="expiration"/>.
    /// </summary>
    /// <param name="expiration">How long the queue may stay without consumers before the broker deletes it.</param>
    internal void MarkExpiring(TimeSpan expiration)
    {
        AutoDelete = false;
        Arguments = Arguments.SetItem("x-expires", (int)expiration.TotalMilliseconds);
    }

    /// <summary>
    /// Declares this queue on the broker using the specified channel.
    /// </summary>
    /// <param name="channel">The RabbitMQ channel to use for declaring the queue.</param>
    /// <param name="connection">The connection that owns the channel.</param>
    /// <param name="cancellationToken">A token to cancel the provisioning operation.</param>
    public async Task ProvisionAsync(IChannel channel, IConnection connection, CancellationToken cancellationToken)
    {
        var arguments = Arguments;

        // RabbitMQ 3.x rejects a delivery limit of -1. It applies no limit when the argument is absent.
        if (connection.IsRabbitMQ3() && arguments.TryGetValue("x-delivery-limit", out var limit) && limit is -1)
        {
            arguments = arguments.Remove("x-delivery-limit");
        }

        await channel
            .QueueDeclareAsync(
                CachedName.Value,
                Durable,
                Exclusive,
                AutoDelete,
                arguments,
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
    }
}
