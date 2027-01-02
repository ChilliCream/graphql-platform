using static Foam.Analyzers.AnalyzerResources;

namespace Foam.Analyzers.Helpers;

internal static class ThrowHelper
{
    public static void MissingDiagnosticWhat()
        => throw new InvalidOperationException(ThrowHelper_MissingDiagnosticWhat);
}
