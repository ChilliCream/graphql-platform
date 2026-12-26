namespace Foam.AotTests;

internal static class ThrowHelper
{
    public static InvalidOperationException Unexpected(string scenario, object expected, object actual)
        => new($"{scenario}: expected {expected}, got {actual}.");
}
