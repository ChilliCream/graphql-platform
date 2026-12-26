namespace Mocha;

internal sealed class StreamFailureDescriptor : IStreamFailureDescriptor
{
    // Blocking is the only action, so there is nothing to record.
    public IStreamFailureDescriptor Block() => this;
}
