namespace Foam.AotTests;

internal sealed record Lease(int Value) : IDisposable
{
    public int Releases { get; private set; }

    public void Dispose() => Releases++;
}
