namespace Mocha;

internal sealed class RequestResponseFeature(object response)
{
    public object Response { get; } = response;
}
