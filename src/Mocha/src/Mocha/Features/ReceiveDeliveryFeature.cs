using Mocha.Features;

namespace Mocha;

/// <summary>
/// A pooled feature of a receive context that identifies the delivery being processed.
/// </summary>
public sealed class ReceiveDeliveryFeature : IPooledFeature
{
    /// <summary>
    /// Gets or sets the id of the copy of the message being processed, or <c>null</c> when the
    /// transport does not set one.
    /// </summary>
    public string? DeliveryId { get; set; }

    /// <inheritdoc />
    public void Initialize(object state)
    {
        DeliveryId = null;
    }

    /// <inheritdoc />
    public void Reset()
    {
        DeliveryId = null;
    }
}
