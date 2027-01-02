using Microsoft.CodeAnalysis;

namespace Foam.Testing.Compilation;

internal static class ThrowHelper
{
    internal static InvalidOperationException GeneratorFailed(Exception exception)
        => new(FoamTestingCompilationResources.ThrowHelper_GeneratorFailed, exception);

    internal static InvalidOperationException NoAnalyzers()
        => new(FoamTestingCompilationResources.ThrowHelper_NoAnalyzers);

    internal static InvalidOperationException AnalyzersFailed(IEnumerable<Diagnostic> diagnostics)
        => new(WithDiagnostics(FoamTestingCompilationResources.ThrowHelper_AnalyzersFailed, diagnostics));

    internal static InvalidOperationException CompilationFailed(IEnumerable<Diagnostic> diagnostics)
        => new(WithDiagnostics(FoamTestingCompilationResources.ThrowHelper_CompilationFailed, diagnostics));

    internal static InvalidOperationException UnexpectedFoamDiagnostics(IEnumerable<Diagnostic> diagnostics)
        => new(WithDiagnostics(FoamTestingCompilationResources.ThrowHelper_UnexpectedFoamDiagnostics, diagnostics));

    private static string WithDiagnostics(string heading, IEnumerable<Diagnostic> diagnostics)
        => heading + Environment.NewLine + string.Join(Environment.NewLine, diagnostics.Select(Format));

    // Location is null, against its annotation, for some errors that Roslyn finds in broken code. ToString throws then.
    private static string Format(Diagnostic diagnostic)
        => diagnostic.Location is null
            ? $"{diagnostic.Severity.ToString().ToLowerInvariant()} {diagnostic.Id}: {diagnostic.GetMessage()}"
            : diagnostic.ToString();
}
