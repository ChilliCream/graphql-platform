using Mocha.Features;

namespace Mocha;

/// <summary>
/// A pooled feature of a dispatch context in which the transport hands over what it knows of a send, for the
/// report that the send returned.
/// </summary>
internal sealed class DispatchDeliveryFeature : IPooledFeature
{
    /// <summary>
    /// Gets or sets the broker that took the send, or <c>null</c> when the transport does not set one.
    /// </summary>
    public string? Broker { get; set; }

    /// <summary>
    /// Gets or sets the id that the copies of the send share, or <c>null</c> when the transport does not set one.
    /// </summary>
    public string? DeliveryId { get; set; }

    /// <summary>
    /// Gets or sets whether the broker may have delivered the message of a send that failed.
    /// </summary>
    public bool MayBeDelivered { get; set; }

    /// <inheritdoc />
    public void Initialize(object state)
    {
        Broker = null;
        DeliveryId = null;
        MayBeDelivered = false;
    }

    /// <inheritdoc />
    public void Reset()
    {
        Broker = null;
        DeliveryId = null;
        MayBeDelivered = false;
    }
}
