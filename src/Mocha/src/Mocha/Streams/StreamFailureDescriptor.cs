namespace Mocha;

internal sealed class StreamFailureDescriptor(StreamEndpointConfiguration configuration)
    : IStreamFailureDescriptor
{
    public IStreamFailureDescriptor Block()
    {
        configuration.DeadLettersOnFailure = false;
        return this;
    }

    public IStreamFailureDescriptor DeadLetter()
    {
        configuration.DeadLettersOnFailure = true;
        return this;
    }
}
