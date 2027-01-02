using Mocha.Features;

namespace Mocha;

/// <summary>
/// Holds the response of a request handler until the reply is sent, so that middleware can read it.
/// </summary>
internal sealed class RequestResponseFeature : IPooledFeature
{
    public object? Response { get; set; }

    public void Initialize(object state) => Response = null;

    public void Reset() => Response = null;
}
