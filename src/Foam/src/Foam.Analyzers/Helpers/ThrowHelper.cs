namespace Foam.Analyzers.Helpers;

internal static class ThrowHelper
{
    public static void MissingDiagnosticWhat()
        => throw new InvalidOperationException("A Foam diagnostic requires a What message part.");
}
