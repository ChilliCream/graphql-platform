namespace Mocha;

/// <summary>
/// Holds the response of a request handler until the reply is sent, so that middleware can read it.
/// </summary>
internal sealed class RequestResponseFeature(object response)
{
    public object Response { get; } = response;
}
