namespace Foam.AspNetCore.Tests;

[Step]
internal readonly partial record struct ThrowNotSupported
{
    private int Execute() => throw new NotSupportedException("Not supported.");
}
