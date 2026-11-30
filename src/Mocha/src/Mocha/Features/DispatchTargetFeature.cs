using Mocha.Features;
using Mocha.Middlewares;

namespace Mocha;

/// <summary>
/// Replaces the last step of the dispatch pipeline for a single dispatch.
/// </summary>
public sealed class DispatchTargetFeature : IPooledFeature
{
    /// <summary>
    /// Gets or sets the delegate that runs at the end of the dispatch pipeline instead of the
    /// transport send. When <see langword="null"/>, the endpoint sends to the transport.
    /// </summary>
    public DispatchDelegate? Target { get; set; }

    /// <inheritdoc />
    public void Initialize(object state)
    {
        Target = null;
    }

    /// <inheritdoc />
    public void Reset()
    {
        Target = null;
    }
}
