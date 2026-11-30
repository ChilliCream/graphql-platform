namespace Mocha.Outbox;

internal static class ThrowHelper
{
    public static Exception EnvelopeNotSet()
        => new InvalidOperationException("Envelope is not set");
}
